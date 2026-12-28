using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Loops that take blocks from the front of a list nothing else in them can see (#3749): read from an offset, erased once.</summary>
[TestFixture]
public sealed class CppFrontTests {

  private const string Loop = "while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += block[0]; }";

  private static string TakeOf(string type, string name = "Take") => $$"""
      private static List<{{type}}> {{name}}(List<{{type}}> l, int c) {
        int n = l.Count;
        int i = Math.Min(0, n);
        int k = Math.Min(Math.Max(c, 0), n - i);
        var r = new List<{{type}}>();
        while (k > 0) { r.Add(l[i]); l.RemoveAt(i); k--; }
        return r;
      }
    """;

  /// <summary>A class with a buffer, <paramref name="members"/> and the function that takes from the front.</summary>
  private static string Class(string members, string type = "int", string kind = "sealed") => $$"""
    using System;
    using System.Collections.Generic;

    public {{kind}} class Blocks {
      private List<{{type}}> _buffer = new List<{{type}}>();
      private List<{{type}}> _other = new List<{{type}}>();
      private int _sum;

      public int Total() => this._sum;

      public void Add({{type}} value) => this._buffer.Add(value);

      {{members}}

    {{TakeOf(type)}}
    }
    """.ReplaceLineEndings("\n");

  private static string SourceOf(IrModule module, CppProfile? profile = null)
    => CppEmitter.Emit(module, profile ?? CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>The module as the shared passes leave it, which is what the backend is given.</summary>
  private static IrModule Shared(IrModule module) => IrPassPipeline.Default.Run(Optimizer.Run(module, new OptimizerOptions()).Module, new OptimizerOptions()).Module;

  private static IrModule Imported(string source) => Shared(ImportCSharp(source));

  private static string Emitted(string source) => Emitted(Imported(source));

  [Test]
  public void AField_IsReadFromAnOffset() {
    var module = Imported(Class($"public void Run() {{ {Loop} }}"));
    foreach (var profile in AllProfiles)
      Assert.That(SourceOf(Legalize(module, profile), profile), Does.Contain("""
          for (PlyFront<std::int32_t> ply_front1(this->buffer); static_cast<std::int32_t>(ply_front1.size()) >= 3;) {
            std::vector<std::int32_t> block = ply_front1.take(3);
        """.ReplaceLineEndings("\n")));
  }

  private static readonly string[] _taken = [
    // What is done with the list outside the loop hides no name of it.
    $"public int Run() {{ {Loop} return this._buffer.Count + this._buffer[0]; }}",
    $"public void Run() {{ {Loop} this._buffer = new List<int>(); this._buffer.Clear(); }}",
    $"public void Run() {{ {Loop} }} public void Reset() {{ var fresh = new List<int>(); fresh.Add(1); this._buffer = fresh; }}",
    $"public void Run() {{ var same = this._buffer; same.Add(4); {Loop} }}",
    $"public void Run() {{ {Loop} foreach (var b in this._buffer) this._sum += b; }}",
    $"public void Run() {{ {Loop} this.Last(this._buffer); }} private void Last(List<int> rest) {{ this._sum += rest.Count; }}",
    $"public Blocks Copy() {{ var copy = new Blocks(); copy._buffer = this._buffer; return copy; }} public void Run() {{ {Loop} }}",
    // What the loop does beside the list.
    "public void Run() { while (this._buffer.Count > 0) { var size = Math.Min(16, this._buffer.Count); var block = Take(this._buffer, size); while (block.Count < 16) block.Add(0); this._sum += block[15]; } }",
    "public List<int> Run() { var output = new List<int>(); while (this._buffer.Count >= 2) { var block = Take(this._buffer, 2); foreach (var b in block) output.Add(b); } return output; }",
    "public void Run() { while (this._buffer.Count >= 2) { var block = Take(this._buffer, 2); this.Keep(block); } } private void Keep(List<int> block) { this._other.Add(block[0]); }",
    "public void Run() { while (this._buffer.Count >= 4) { while (this._buffer.Count >= 4 && this._sum < 9) { this._sum += Take(this._buffer, 2)[0]; } this._sum = 0; } }",
    $"public void Run() {{ {Loop} }} public int[] Rest() {{ this._buffer.Insert(0, 7); this._buffer[1] = 8; this._buffer.RemoveAt(0); return this._buffer.ToArray(); }}",
    $"public void Run(int[] data) {{ this._buffer = new List<int>(data); {Loop} }}",
    $"public void Run() {{ {Loop} }} public void Reset() {{ this._buffer = Fresh(); }} private static List<int> Fresh() {{ var r = new List<int>(); r.Add(1); return r; }}",
    // A list of its own in a variable.
    "public int Run() { var list = new List<int> { 1, 2, 3, 4 }; while (list.Count >= 3) { var block = Take(list, 3); this._sum += block[0]; } return list.Count; }",
    "public int Run(int[] data) { var list = new List<int>(); foreach (var b in data) list.Add(b); while (list.Count >= 3) { var block = Take(list, 3); this._sum += block[0]; } return list.Count; }",
    "public int Run() { var list = Copied(this._other); while (list.Count >= 3) { var block = Take(list, 3); this._sum += block[0]; } return list.Count; } private static List<int> Copied(List<int> l) { var r = new List<int>(); foreach (var b in l) r.Add(b); return r; }"
  ];

  [TestCaseSource(nameof(_taken))]
  public void AListNothingElseSees_IsTakenFromTheFront(string members)
    => Assert.That(Emitted(Class(members)).Split("for (PlyFront<").Length, Is.EqualTo(2));

  private const string Called = "while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this.Seen(block); }";
  private const string OfVariable = "while (list.Count >= 3) { var block = Take(list, 3); this._sum += block[0]; }";

  private static IEnumerable<TestCaseData> Seen() {
    TestCaseData Case(string name, string members) => new TestCaseData(members).SetArgDisplayNames(name);

    yield return Case("the loop reads an element", "public void Run() { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += this._buffer[0]; } }");
    yield return Case("the loop appends", "public void Run() { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._buffer.Add(block[0]); } }");
    yield return Case("the loop passes the list on", "public void Run() { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this.Last(this._buffer); } } private void Last(List<int> rest) { this._sum += rest.Count; }");
    yield return Case("the loop replaces the list", "public void Run() { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._buffer = new List<int>(); } }");
    yield return Case("the loop reads the field of another object", "public void Run(Blocks other) { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += other._buffer.Count; } }");
    yield return Case("the object is replaced", "public void Run(Blocks other) { while (other._buffer.Count >= 3) { var block = Take(other._buffer, 3); other = this; } }");
    yield return Case("the loop takes nothing", "public void Run() { while (this._buffer.Count >= 3) { this._sum += 1; break; } }");
    yield return Case("the length is not read first", "public void Run() { while (this._sum < 9 && this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += block[0]; } }");

    yield return Case("a called function reads the field", $"public void Run() {{ {Called} }} private void Seen(List<int> block) {{ this._sum += this._buffer.Count; }}");
    yield return Case("a called function calls one that appends", $"public void Run() {{ {Called} }} private void Seen(List<int> block) {{ this.Deeper(); }} private void Deeper() {{ this._buffer.Add(1); }}");
    yield return Case("a called function replaces the list", $"public void Run() {{ {Called} }} private void Seen(List<int> block) {{ this._buffer = new List<int>(); }}");
    yield return Case("a function value is called", "public void Run(Func<int, int> f) { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += f(block[0]); } }");

    yield return Case("a second name in the loop", "public void Run() { var same = this._buffer; while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += same.Count; } }");
    yield return Case("a parameter in the loop", "public void Run(List<int> given) { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += given.Count; } }");
    yield return Case("a new list in the loop that is stored in the field", "public void Run() { var fresh = new List<int>(); this._buffer = fresh; while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += fresh.Count; } }");

    yield return Case("the field is given a parameter", $"public void Run() {{ {Loop} }} public void Set(List<int> given) {{ this._buffer = given; }}");
    yield return Case("the field is given another field", $"public void Run() {{ {Loop} }} public void Swap() {{ this._buffer = this._other; }}");
    yield return Case("the field is given what a function keeps", $"public void Run() {{ {Loop} }} public void Swap() {{ this._buffer = this.Kept(); }} private List<int> Kept() {{ return this._other; }}");
    yield return Case("the field is given a list that is kept elsewhere", $"public void Run() {{ {Loop} }} public void Swap() {{ var fresh = new List<int>(); this._other = fresh; this._buffer = fresh; }}");
    yield return Case("the field is given a variable that changes", $"public void Run() {{ {Loop} }} public void Swap() {{ var fresh = new List<int>(); fresh = this._other; this._buffer = fresh; }}");
    yield return Case("the field is returned", $"public void Run() {{ {Loop} }} public List<int> All() {{ return this._buffer; }}");
    yield return Case("the field is stored elsewhere", $"public void Run() {{ {Loop} }} public void Swap() {{ this._other = this._buffer; }}");
    yield return Case("the field is given to a function that keeps it", $"public void Run() {{ {Loop} this.Hold(this._buffer); }} private void Hold(List<int> rest) {{ this._other = rest; }}");
    yield return Case("the field is given to a function that passes it to itself", $"public void Run() {{ {Loop} this.Hold(this._buffer, 2); }} private void Hold(List<int> rest, int n) {{ if (n > 0) this.Hold(rest, n - 1); }}");
    yield return Case("the field is given to a function that captures it", $"public void Run() {{ {Loop} this._sum += Hold(this._buffer)(); }} private static Func<int> Hold(List<int> rest) {{ return () => rest.Count; }}");
    yield return Case("the field is given to a sequence", $"public void Run() {{ {Loop} foreach (var b in Each(this._buffer)) this._sum += b; }} private static IEnumerable<int> Each(List<int> rest) {{ foreach (var b in rest) yield return b; }}");
    yield return Case("the field in a choice", $"public void Run() {{ {Loop} var one = this._sum > 3 ? this._buffer : this._other; this._sum += one.Count; }}");

    yield return Case("a variable that is a parameter", $"public void Run(List<int> list) {{ {OfVariable} }}");
    yield return Case("a variable that is a field", $"public void Run() {{ var list = this._other; {OfVariable} }}");
    yield return Case("a variable that is assigned", $"public void Run() {{ var list = new List<int>(); list = new List<int>(); {OfVariable} }}");
    yield return Case("a variable that is kept", $"public void Run() {{ var list = new List<int>(); this._other = list; {OfVariable} }}");
    yield return Case("a variable a closure captures", $"public Func<int> Run() {{ var list = new List<int>(); Func<int> count = () => list.Count; {OfVariable} return count; }}");
    yield return Case("a variable of a function that keeps the list", $"public void Run() {{ var list = this.Some(); {OfVariable} }} private List<int> Some() {{ var r = new List<int>(); this._other = r; return r; }}");
    yield return Case("a variable of a function that changes its mind", $"public void Run() {{ var list = this.Some(); {OfVariable} }} private List<int> Some() {{ var r = new List<int>(); r = this._other; return r; }}");
    yield return Case("a variable of a function that returns a second name", $"public void Run() {{ var list = this.Some(); {OfVariable} }} private List<int> Some() {{ var r = this._other; r.Add(1); return r; }}");
    yield return Case("a variable of a function with two variables of one name", $"public void Run() {{ var list = Some(this._other); {OfVariable} }} private static List<int> Some(List<int> l) {{ {{ var r = new List<int>(); r.Add(1); l.Add(r.Count); }} {{ var r = l; r.Add(2); return r; }} }}");
    yield return Case("two second names that swap theirs", $"public void Run() {{ {Loop} }} public void Swap(int n) {{ if (n > 3) {{ var r = this._buffer; r.Add(1); var s = r; s.Add(n); r.Add(2); }} else {{ var s = this._buffer; s.Add(1); var r = s; r.Add(n); s.Add(2); }} }}");
    yield return Case("a variable of a function that returns one of two", $"public void Run() {{ var list = this.Some(3); {OfVariable} }} private List<int> Some(int n) {{ if (n > this._sum) return this._other; return new List<int>(); }}");
  }

  [Test]
  public void TwoLoopsWithVariablesOfOneName_AreBothTakenFromTheFront()
    => Assert.That(Emitted(Class($"public void Run() {{ {Loop} this._buffer.Add(1); {Loop} }}")).Split("for (PlyFront<"), Has.Length.EqualTo(3));

  [TestCaseSource(nameof(Seen))]
  public void AListSomethingElseMaySee_IsShortenedBlockByBlock(string members) => Assert.That(Emitted(Class(members)), Does.Not.Contain("PlyFront"));

  [Test]
  public void AnOverrideThatReadsTheField_KeepsTheLoop() {
    static string Source(string read) => Class("public void Run() { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this.Seen(block); } } protected int Rest() { return this._buffer.Count; } protected virtual void Seen(List<int> block) { this._sum += block[0]; }", kind: "")
      + $"\npublic sealed class More : Blocks {{ private int _seen; protected override void Seen(List<int> block) {{ this._seen += {read}; }} }}";
    Assert.That(Emitted(Source("block.Count")), Does.Contain("PlyFront"));
    Assert.That(Emitted(Source("this.Rest()")), Does.Not.Contain("PlyFront"));
  }

  [Test]
  public void AnInterfaceNothingImplements_MayKeepTheList()
    => Assert.That(Emitted(Class($"public void Run(ISink sink) {{ {Loop} sink.See(this._buffer); }}") + "\npublic interface ISink { void See(List<int> list); }"), Does.Not.Contain("PlyFront"));

  [TestCase("byte")]
  [TestCase("ulong")]
  [TestCase("double")]
  public void Numbers_AreTakenFromTheFront(string type)
    => Assert.That(Emitted(Class("public void Run() { while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); this._sum += block.Count; } }", type)), Does.Contain("PlyFront<"));

  [TestCase("Math.Min(0, n)", "Math.Min(1, n)")]
  [TestCase("Math.Max(c, 0)", "Math.Max(c, 1)")]
  [TestCase("Math.Max(c, 0)", "Math.Max(n, 0)")]
  [TestCase("n - i)", "n - c)")]
  [TestCase("l.RemoveAt(i);", "l.RemoveAt(i); r.Add(1);")]
  [TestCase("return r;", "return l;")]
  public void AnotherFunction_TakesNothing(string part, string other) {
    var source = Class($"public void Run() {{ {Loop} }}");
    Assert.That(source, Does.Contain(part));
    Assert.That(Emitted(source.Replace(part, other, StringComparison.Ordinal)), Does.Not.Contain("PlyFront"));
  }

  private static string OfScript(string body) {
    var imported = JavaScriptFrontend.Import("blocks.js", $$"""
      /** @param {Uint8Array} data @param {number} n @returns {number} */
      export function run(data, n) {
        const a = []; let sum = 0;
        {{body}}
        return sum;
      }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    return Emitted(Shared(imported.Module!));
  }

  /// <summary>JavaScript's helper is a function of the module; it goes with its last call.</summary>
  [TestCase("a.splice(0, 4)", "", false)]
  [TestCase("a.splice(0, n)", "", false)]
  [TestCase("a.splice(0, 4)", "const c = [1, 2, 3, 4, 5]; for (let i = 0; i < data.length; ++i) c.push(data[i]); const d = c.splice(0, 4); sum += d.length + c.length;", true)]
  public void TheFunctionOfASplice_IsWrittenWhereItIsCalled(string take, string rest, bool isWritten) {
    var source = OfScript($"for (let i = 0; i < data.length; ++i) a.push(data[i]); while (a.length >= 4) {{ const b = {take}; sum = (sum + b[0]) | 0; }} {rest}");
    Assert.That(source, Does.Contain("PlyFront<"));
    Assert.That(source.Contains("splice", StringComparison.Ordinal), Is.EqualTo(isWritten));
  }

  /// <summary>A length that is converted before it is compared is still what the condition reads first.</summary>
  [Test]
  public void AConvertedLength_IsReadFirst()
    => Assert.That(OfScript("for (let i = 0; i < data.length; ++i) a.push(data[i]); while (a.length >= n) { const b = a.splice(0, 4); sum = (sum + b[0]) | 0; }"), Does.Match(@"for \(PlyFront<std::uint8_t> ply_front1\(a\); .*ply_front1\.size\(\).* >= n;\)"));

  /// <summary>Truth values are taken as numbers are; what holds memory of its own would be freed later than it was.</summary>
  [TestCase("data[i] > 3", "b[0] ? 1 : 0", true)]
  [TestCase("'x' + data[i]", "b[0].length", false)]
  public void OnlyPlainElements_AreTakenFromTheFront(string element, string read, bool isTaken)
    => Assert.That(OfScript($"for (let i = 0; i < data.length; ++i) a.push({element}); while (a.length >= 4) {{ const b = a.splice(0, 4); sum = (sum + ({read})) | 0; }}")
      .Contains("PlyFront<", StringComparison.Ordinal), Is.EqualTo(isTaken));

  private static string Emitted(IrModule module) => SourceOf(Legalize(module, CppProfile.Cpp20));

  /// <summary>The blocks and what is left of the list, beside the same loop on a list a second name keeps from the rewrite.</summary>
  [Test, Category("Slow")]
  public void Blocks_AreThoseOfTheLoop([Values] CppStandard standard) {
    const string Body = """
      int count = 0;
      while (LIST.Count > 0) {
        if (++count > 9) break;
        var block = TAKE(LIST, size);
        this._sum = this._sum * 31 + block.Count;
        foreach (var b in block) this._sum = this._sum * 31 + b;
        if (how == 1 && count == 2) break;
        if (how == 2 && count == 2) return -LIST.Count;
        if (how == 3 && count == 2) throw new InvalidOperationException();
        if (how == 4 && count == 1) continue;
        this._sum += LIST.Count;
      }
      """;
    var source = Class($$"""
      public void Give(int value) => this._other.Add(value);
      public List<int> Shown() => this._other;
      public int Left() => this._buffer.Count * 1000 + (this._buffer.Count > 0 ? this._buffer[0] : 0);
      public int OtherLeft() => this._other.Count * 1000 + (this._other.Count > 0 ? this._other[0] : 0);
      public int Once(int size, int how) { {{Body.Replace("LIST", "this._buffer").Replace("TAKE", "Take")}} return 1; }
      public int Each(int size, int how) { {{Body.Replace("LIST", "this._other").Replace("TAKE", "Take")}} return 1; }
      """);
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(Imported(source), profile);
    Assert.That(SourceOf(module, profile).Split("for (PlyFront<").Length, Is.EqualTo(2));
    var header = CppEmitter.Emit(module, profile)[0].Path;
    var output = CompileAndRun(module, profile, $$"""
      #include "{{header}}"
      #include <exception>
      #include <iostream>
      #include <memory>

      template <typename F>
      static int result(F call) {
        try {
          return call();
        } catch (const std::exception&) {
          return 77;
        }
      }

      int main() {
        int checked = 0;
        for (int length : {0, 1, 2, 7, 8})
          for (int size : {-1, 0, 1, 3, 7, 8, 9})
            for (int how = 0; how < 5; ++how) {
              const auto once = std::make_shared<{{header[..^4]}}::Blocks>(), each = std::make_shared<{{header[..^4]}}::Blocks>();
              for (int i = 0; i < length; ++i) {
                once->add(i + 1);
                each->give(i + 1);
              }
              const int a = result([&] { return once->once(size, how); }), b = result([&] { return each->each(size, how); });
              if (a != b || once->total() != each->total() || once->left() != each->other_left())
                std::cout << length << ' ' << size << ' ' << how << " differs\n";
              ++checked;
            }
        std::cout << checked;
      }
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-g0"] : []);
    Assert.That(output, Is.EqualTo("175"));
  }

  /// <summary>A list that is <c>null</c> throws when its length is read.</summary>
  [Test, Category("Slow")]
  public void AListThatIsNull_Throws() {
    var profile = CppProfile.Cpp20;
    var module = Legalize(Imported(Class("public void Start() { this._buffer = new List<int>(); } public int Run() { while (this._buffer.Count >= 2) { var block = Take(this._buffer, 2); this._sum = this._sum * 4 + block[0] * 2 + block[1]; } return this._buffer.Count; }").Replace("_buffer = new List<int>();\n  private", "_buffer;\n  private", StringComparison.Ordinal)), profile);
    Assert.That(SourceOf(module, profile), Does.Contain("PlyFront<std::int32_t> ply_front1(ply_deref(this->buffer))"));
    var header = CppEmitter.Emit(module, profile)[0].Path;
    var output = CompileAndRun(module, profile, $$"""
      #include "{{header}}"
      #include <exception>
      #include <iostream>
      #include <memory>

      int main() {
        const auto blocks = std::make_shared<{{header[..^4]}}::Blocks>();
        try {
          std::cout << blocks->run();
        } catch (const std::exception&) {
          std::cout << "thrown ";
        }
        blocks->start();
        for (int value : {1, 0, 1, 1, 0})
          blocks->add(value);
        std::cout << blocks->run() << blocks->total();
      }
      """);
    Assert.That(output, Is.EqualTo("thrown 111"));
  }

}
