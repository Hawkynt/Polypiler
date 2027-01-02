using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp.Projects;

/// <summary>
/// An import for the sake of some entries (#4570): it computes what the C# compiler's build of all the files
/// does, and what the entries do not reach is neither lowered nor reported.
/// </summary>
[TestFixture]
public sealed class CSharpEntryTests {

  /// <summary>A class no import takes, of a package nobody has, which every test has beside its files.</summary>
  private const string Spoiler = "using Newtonsoft.Json; namespace Bad { public static class Spoiler { public static object F(dynamic d) => JsonConvert.SerializeObject(d); } }";

  private static readonly Lazy<MetadataReference[]> _runtime = new(() => [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)).Select(path => MetadataReference.CreateFromFile(path))]);

  private static CSharpSource[] Files(params string[] texts) => [.. texts.Select((text, index) => new CSharpSource($"{(char)('A' + index)}.cs", text))];

  private static ImportResult Import(CSharpSource[] files, params string[] entries) => CSharpFrontend.Import(files, new CSharpImportOptions { Entries = entries });

  private static string[] Reasons(ImportResult result) => [.. result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message} {diagnostic.File}:{diagnostic.Line}:{diagnostic.Column}")];

  /// <summary>Many imports at once end: none waits for threads of the pool that the others hold (#4570).</summary>
  [Test, NonParallelizable]
  public void ManyImportsAtOnce_DoNotWaitForEachOther() {
    var files = Files("public static class C { public static int F(int n) => D.G(n) + 1; }", "public static class D { public static int G(int n) => n * 2; }");
    var imports = Enumerable.Range(0, 32 * Environment.ProcessorCount).Select(_ => Task.Run(() => Import(files).Module)).ToArray();
    Assert.That(Task.WaitAll(imports, TimeSpan.FromMinutes(1)), Is.True, $"{imports.Count(import => !import.IsCompleted)} of {imports.Length} imports still wait");
    Assert.That(imports.Select(import => import.Result), Is.All.Not.Null);
  }

  private static IrModule Agrees(string entry, params string[] texts) {
    var result = Import(Files([.. texts, Spoiler]), entry);
    Assert.That(Reasons(result), Is.Empty);
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    using var image = new MemoryStream();
    var built = CSharpCompilation.Create("Entry" + Guid.NewGuid().ToString("N"), texts.Select(text => CSharpSyntaxTree.ParseText(text)), _runtime.Value, new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true)).Emit(image);
    Assert.That(built.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    var original = Assembly.Load(image.ToArray()).GetTypes().Single(type => type.Name == "C").GetMethod("F")!;
    foreach (var n in new[] { 0, 1, 7, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(result.Module!, call), Is.EqualTo(PrototypeFixture.InvokedOutcome(original, call)), call.ToString());
    }

    return result.Module!;
  }

  /// <summary>What a name reaches: the files beside hold what is needed and a use of something no import takes.</summary>
  [TestCase("public static class C { public static int F(int n) => D.N + n; }", "public static class D { public const int N = 7; public static object Bad(dynamic d) => d; }", TestName = "a constant")]
  [TestCase("public static class C { public static int F(int n) => G(n); private static int G(int n) => n * 2; private static object Bad(dynamic d) => d; }", "", TestName = "a private method")]
  [TestCase("public static class C { public static int F(int n) => new P(n).V; }", "public class P(int v) { public int V => v * 2; public object Bad(dynamic d) => d; }", TestName = "a primary constructor")]
  [TestCase("public static class C { public static int F(int n) => new P(n).V; }", "public class P { private readonly int _v; public P(int v) { this._v = v; } public P(string s) { System.Threading.Thread.Sleep(1); this._v = 1; } public int V => this._v + 1; }", TestName = "one of two constructors")]
  [TestCase("public static class C { public static int F(int n) => new Q(n).V(); }", "public abstract class P { private readonly int _b; protected P() { this._b = 5; } public abstract int V(); public virtual object Bad(dynamic d) => d; protected int B => this._b; } public class Q : P { private readonly int _n; public Q(int n) { this._n = n; } public override int V() => this._n + this.B; public override object Bad(dynamic d) => d; }", TestName = "the constructor of the base and an override")]
  [TestCase("public static class C { public static int F(int n) => G(new Q(n)); private static int G(IV v) => v.V(); }", "public interface IV { int V(); object Bad(dynamic d); } public class Q : IV { private readonly int _n; public Q(int n) { this._n = n; } public int V() => this._n + 1; public object Bad(dynamic d) => d; }", TestName = "the member an interface needs")]
  [TestCase("public static class C { public static int F(int n) { var a = new V { X = n }; var b = new V { X = 2 }; return (a + b).X; } }", "public struct V { public int X; public static V operator +(V a, V b) => new V { X = a.X + b.X }; public static object Bad(dynamic d) => d; }", TestName = "an operator")]
  [TestCase("public static class C { public static int F(int n) => s_a[n & 1]; private static readonly int[] s_a = D.Make(3); private static readonly object s_bad = D.Bad(1); }", "public static class D { public static int[] Make(int n) => new[] { n, n + 1 }; public static object Bad(dynamic d) => d; }", TestName = "the initializer of a static field")]
  [TestCase("public static class C { public static int F(int n) => (int)(L)(n & 1); }", "public enum L { None, One } public delegate object Bad(dynamic d);", TestName = "an enum")]
  [TestCase("namespace N.M { public static class C { public static int F(int n) => Outer.In.G(n); } }", "namespace N { public static class Outer { public static class In { public static int G(int n) => n + 4; public static object Bad(dynamic d) => d; } public static object Bad(dynamic d) => d; } }", TestName = "a nested class of an outer namespace")]
  [TestCase("using A1 = Q.G; public static class C { public static int F(int n) => A1.Of(n); }", "namespace Q { public static class G { public static int Of(int n) => n - 1; } }", TestName = "an alias")]
  [TestCase("using static Q.G; public static class C { public static int F(int n) => Of(n); }", "namespace Q { public static class G { public static int Of(int n) => n - 1; public static object Bad(dynamic d) => d; } }", TestName = "a static using")]
  [TestCase("public static partial class C { public static int F(int n) => G(n); }", "public static partial class C { private static int G(int n) => n + 9; private static object Bad(dynamic d) => d; }", TestName = "the other part of a class")]
  [TestCase("public static class C { public static int F(int n) => G<int>(n); private static T G<T>(T x) => x; private static object Bad<T>(dynamic d) => d; }", "", TestName = "a generic method")]
  public void WhatAnEntryNeeds_IsThere_AndNothingElse(string first, string second) {
    var module = Agrees("C.F", first, second);
    Assert.That(module.Functions.Select(function => function.Name), Has.None.Contains("Bad"));
  }

  /// <summary>Whatever the import takes of the language: what is left of the files still compiles, and nothing unneeded is in it.</summary>
  [TestCase("foreach (var x in new S()) n += x; return n;", "class S { public E GetEnumerator() => new(); public object Bad() => null!; } struct E { int _i; public int Current => this._i; public bool MoveNext() => ++this._i < 3; }", TestName = "foreach by pattern")]
  [TestCase("foreach (var (a, b) in new[] { new R(n, 2) }) n += a * b; return n;", "record R(int A, int B) { public object Bad() => null!; }", TestName = "foreach of parts")]
  [TestCase("foreach (var x in n) { } return n;", "static class E { public static System.Collections.Generic.IEnumerator<int> GetEnumerator(this int n) { yield return n; } public static object Bad() => null!; }", TestName = "foreach by extension")]
  [TestCase("var (a, b) = new P(); int c; (c, (a, b)) = (1, new P()); return a + b + c;", "class P { public object Bad() => null!; } static class E { public static void Deconstruct(this P p, out int a, out int b) => (a, b) = (1, 2); }", TestName = "a deconstruction by extension")]
  [TestCase("return n.Twice();", "static class E { public static int Twice(this int x) => x * 2; public static object Bad(this object d) => d; }", TestName = "an extension method")]
  [TestCase("return n.Half + int.Three;", "static class E { extension(int x) { public int Half => x / 2; public object Bad => null!; } extension(int) { public static int Three => 3; } }", TestName = "an extension block")]
  [TestCase("var l = new L { n, 2 }; return l.N;", "class L : System.Collections.IEnumerable { public int N; public void Add(int x) => this.N += x; System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null!; public object Bad() => null!; }", TestName = "a collection initializer")]
  [TestCase("M m = n; int k = (int)m; return k;", "class M { public int N; public static implicit operator M(int n) => new() { N = n }; public static explicit operator int(M m) => m.N; public object Bad() => null!; }", TestName = "conversions")]
  [TestCase("return new M() == new M() ? 1 : 2;", "class M { public static bool operator ==(M a, M b) => true; public static bool operator !=(M a, M b) => false; public override bool Equals(object? o) => true; public override int GetHashCode() => 1; public object Bad() => null!; }", TestName = "an operator and its partner")]
  [TestCase("return checked(new M() + new M()).N;", "class M { public int N; public static M operator +(M a, M b) => a; public static M operator checked +(M a, M b) => b; public object Bad() => null!; }", TestName = "a checked operator")]
  [TestCase("using (new D()) using (var d = new D()) return n;", "class D : System.IDisposable { public void Dispose() { } public object Bad() => null!; }", TestName = "using")]
  [TestCase("return G(n).Result;", "", "static async System.Threading.Tasks.Task<int> G(int n) => await new W(); static object Bad() => null!; } class W { public A GetAwaiter() => new(); } struct A : System.Runtime.CompilerServices.INotifyCompletion { public bool IsCompleted => true; public int GetResult() => 4; public void OnCompleted(System.Action a) { }", TestName = "await by pattern")]
  [TestCase("return (from x in new Q() where x > 1 select x * n).N;", "class Q { public int N; public Q Where(System.Func<int, bool> f) => this; public Q Select(System.Func<int, int> f) => this; public object Bad() => null!; }", TestName = "a query by pattern")]
  [TestCase("var x = new X(); return x[^1] + (x is [.., 3] ? 1 : 0) + x[1..].Length;", "class X { public int Length => 3; public int this[int i] => i; public X Slice(int a, int b) => this; public object Bad() => null!; }", TestName = "an index from the end")]
  [TestCase("var x = new X(); x.E += () => { }; x.Raise(); return n;", "class X { public event System.Action? E; public void Raise() => this.E?.Invoke(); public event System.Action? Bad; }", TestName = "an event")]
  [TestCase("return new X().F(n);", "partial class X { public partial int F(int n); public partial int P { get; } } partial class X { public partial int F(int n) => n + this.P; public partial int P => 2; object Bad() => null!; }", TestName = "partial members")]
  [TestCase("return ((I)new X()).F(n) + new X().P;", "interface I { int F(int n); int P { get; } object Bad(); } class X : I { int I.F(int n) => n; int I.P => 1; public int P => 2; object I.Bad() => null!; }", TestName = "explicit implementations")]
  [TestCase("B x = new X(); return x.P + (x.ToString() == \"\" ? 1 : 0);", "abstract class B { public abstract int P { get; } public virtual event System.Action? E; public abstract object Bad(); public void Raise() => this.E?.Invoke(); } class X : B { public override int P => 2; public override event System.Action? E; public override object Bad() => null!; public override string ToString() => \"\"; ~X() { } }", TestName = "overrides")]
  [TestCase("return new X(n).N + new Y(n).N;", "class X { public int N; public X() : this(3) { } public X(int n) => this.N = n; public X(Bad b) { } } class Y : X { public Y(int n) { } public Y(Bad b) : base(b) { } }", TestName = "constructors that name another and that do not")]
  [TestCase("return new Y(n).N;", "class X(int n) { public int N => n; public object Bad() => null!; } class Y(int n) : X(n + 1);", TestName = "a primary constructor of the base")]
  [TestCase("return X.N;", "class X { public const int N = 2; public X(int a) { } } class Y : X { public Y() : base(1) { } }", TestName = "a type whose constructors nobody calls")]
  [TestCase("unsafe { fixed (int* p = new X()) return *p; }", "class X { readonly int[] _a = [1]; public ref int GetPinnableReference() => ref this._a[0]; public object Bad() => null!; }", TestName = "fixed by pattern")]
  [TestCase("S s = default; s.B = n; return s.B + System.Runtime.InteropServices.Marshal.SizeOf<S>();", "struct S { public int A { get; set; } public int B { get; set; } public int C => 1; public object Bad() => null!; }", TestName = "the layout of a struct")]
  [TestCase("H h = new H(1, 1); return F($\"a{n}\");", "", "static int F(H h) => h.N; static object Bad() => null!; } [System.Runtime.CompilerServices.InterpolatedStringHandler] ref struct H(int a, int b) { public int N; public void AppendLiteral(string s) { } public void AppendFormatted(int n) => this.N = n;", TestName = "an interpolation handler")]
  [TestCase("D d = G; X?[] a = new X?[1]; System.Collections.Generic.List<X> l = new(); return d(n) + a.Length + l.Count;", "", "delegate int D(int n); static int G(int n) => n; static object Bad() => null!; } class X { public object Bad() => null!;", TestName = "a delegate, an array and a type argument")]
  [TestCase("unsafe { S* p = null; return p == null ? L(n) : 0; } static int L(int n) => nameof(C.Other).Length + n;", "struct S { public object Bad() => null!; }", "static int Other() => 1; static object Bad() => null!;", TestName = "a pointer, a local function and a name")]
  public void WhatIsLeft_Compiles(string body, string types, string members = "") {
    string[] texts = [$"using System.Linq; public static class C {{ public static int F(int n) {{ {body} }} {members} }}", types + " class Bad { }"];
    var options = new CSharpImportOptions { Entries = ["C.F"] };
    var left = EntrySources.Of(Files(texts), options, Compile);
    Assert.That(Errors(Compile(Files(texts), [])), Is.Empty, "the test itself");
    Assert.That(Errors(Compile(left.Files, left.Usings)), Is.Empty);
    var bad = left.Files.SelectMany(file => CSharpSyntaxTree.ParseText(file.Text).GetRoot().DescendantTokens()).Count(token => token.Text == "Bad");
    Assert.That(bad, Is.Zero, string.Join('\n', left.Files.Select(file => file.Text)));

    CSharpCompilation Compile(IReadOnlyList<CSharpSource> files, IReadOnlyList<string> usings) => CSharpFrontend.Compilation(files, usings, options, LanguageVersion.Latest);

    static IEnumerable<string> Errors(CSharpCompilation compilation) => compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString());
  }

  /// <summary>A static field nothing names stays where its initializer shows elsewhere: the import refuses it, and does not give another value.</summary>
  [TestCase("private static int s_n = 1; private static readonly int s_a = ++s_n; private static readonly int s_b = s_n * 10; public static int F(int n) => s_b + n;", TestName = "a step")]
  [TestCase("private static int s_n = 1; private static readonly int s_a = s_n++; public static int F(int n) => s_n + n;", TestName = "a step behind")]
  [TestCase("private static int s_n = 1; private static readonly int s_a = (s_n = 4); public static int F(int n) => s_n + n;", TestName = "an assignment")]
  [TestCase("private static int s_n = 1; private static readonly int s_a = Set(3); private static int Set(int v) { (s_n, _) = (v, v); return v; } public static int F(int n) => s_n + n;", TestName = "a write in a method it calls")]
  [TestCase("private static int s_n = 1; private static readonly int s_a = Set(ref s_n); private static int Set(ref int v) { v = 3; return v; } public static int F(int n) => s_n + n;", TestName = "a reference")]
  [TestCase("private static readonly System.Collections.Generic.List<int> s_l = new(); private static readonly int s_a = Set(3); private static int Set(int v) { s_l.Add(v); return v; } public static int F(int n) => s_l.Count + n;", TestName = "a call on an object")]
  [TestCase("private static int[] s_t = new int[2]; private static readonly int s_a = Set(3); private static int Set(int v) { (s_t!)[1] = v; return v; } public static int F(int n) => s_t[1] + n;", TestName = "a write to an element")]
  public void AnInitializerThatShows_Stays(string members)
    => Assert.That(Reasons(Import(Files($"public static class C {{ {members} }}"), "C.F")), Is.Not.Empty.And.All.StartsWith("PLY1002 "));

  /// <summary>A type as an entry has its public members; its private ones only where they are needed.</summary>
  [Test]
  public void ATypeAsEntry_HasItsPublicMembers() {
    var result = Import(Files("namespace N; public static class C { public static int F(int n) => n; public static int G(int n) => H(n); private static int H(int n) => n + 1; private static object Bad(dynamic d) => d; }", Spoiler), "C");
    Assert.That(Reasons(result), Is.Empty);
    Assert.That(result.Module!.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "F", "G", "H" }));
    Assert.That(result.Files, Is.EqualTo(new[] { "A.cs" }));
  }

  /// <summary>The entry gives the module its name, though another class comes first.</summary>
  [TestCase("public static class C { public static int F(int n) => A.N + n; }", "C.F", "C")]
  [TestCase("public class C { public int F(int n) => new A().N + n; }", "C", "CModule")]
  public void TheEntry_NamesTheModule(string text, string entry, string name) {
    var first = name == "C" ? "public static class A { public const int N = 1; }" : "public class A { public int N => 1; }";
    Assert.That(Import(Files(first, text), entry).Module!.Name, Is.EqualTo(name));
  }

  /// <summary>Several entries are a union, whole names win over names that end like them.</summary>
  [Test]
  public void Entries_AreNamedByTheirEnds() {
    var files = Files("public static class X { public static int F(int n) => n; }", "namespace P { public static class X { public static int G(int n) => n; public static int G(long n) => 1; public static int H(int n) => n; } public static class Y { public static int K(int n) => n; } }");
    Assert.That(Import(files, "X").Module!.Functions.Select(function => function.Name), Is.EqualTo(new[] { "F" }));
    Assert.That(Import(files, "P.X.G", "Y").Module!.Functions, Has.Count.EqualTo(3));
    Assert.That(Import(files, "P.X.G", "Y").Module!.Name, Is.EqualTo("X"));
  }

  [Test]
  public void AnEntryThatNamesNothing_IsAMistake() {
    var files = Files("namespace P { public static class X { public static int G(int n) => n; } }", "namespace Q { public static class X { public static int G(int n) => n; } }");
    Assert.That(() => Import(files, "Z"), Throws.ArgumentException.With.Message.EqualTo("the entry 'Z' names no type and no member of the C# files"));
    Assert.That(() => Import(files, "P.X.Z"), Throws.ArgumentException.With.Message.EqualTo("the entry 'P.X.Z' names no type and no member of the C# files"));
    Assert.That(() => Import(files, "X.G"), Throws.ArgumentException.With.Message.EqualTo("the entry 'X.G' names several types: P.X, Q.X"));
  }

  /// <summary>What stays is at its line and column, and a directive inside what is left out still holds.</summary>
  [Test]
  public void AnError_IsWhereItStands() {
    const string text = "#define ON\npublic static class C {\n  /* gone */ private static object Bad(dynamic d) {\n#if ON\n    return d;\n#else\n    return null;\n#endif\n  } public static int F(int n) => nothing;\n}\n";
    Assert.That(Reasons(Import(Files(text), "C.F")), Is.EqualTo(new[] { "PLY1000 CS0103: The name 'nothing' does not exist in the current context A.cs:9:35" }));
    Assert.That(Reasons(Import(Files("public static class C { public static int F(int n) => G(n); private static int G(object o) => o is System.Type ? 1 : 2; }"), "C.F")), Is.Not.Empty.And.All.StartsWith("PLY1002 "));
  }

  /// <summary>Test design 4: a type of a package is refused with the package and its place, in a file, among the usings of all and by its whole name.</summary>
  [TestCase("using Newtonsoft.Json; public static class C { public static string F(int n) => JsonConvert.ToString(n); }", "'JsonConvert' is of the package 'Newtonsoft.Json', and packages are not read A.cs:1:81")]
  [TestCase("public static class C { public static string F(int n) => Newtonsoft.Json.JsonConvert.ToString(n); }", "'Newtonsoft' is of the package 'Newtonsoft.Json', and packages are not read A.cs:1:58")]
  [TestCase("using Other.Space; public static class C { public static string F(int n) => Thing.ToString(n); }", "'Thing' is in no C# file of the project, and its packages are not read: Newtonsoft.Json, NUnit A.cs:1:77")]
  public void ATypeOfAPackage_IsRefusedWithIt(string text, string reason)
    => Assert.That(Reasons(CSharpFrontend.Import(Files(text), new CSharpImportOptions { Entries = ["C"], Packages = ["Newtonsoft.Json", "NUnit"] })), Is.EqualTo(new[] { "PLY1007 " + reason }));

  [Test]
  public void WithoutEntries_TheUsingItselfIsRefused() {
    var options = new CSharpImportOptions { Packages = ["NUnit"], Usings = ["global::System"] };
    Assert.That(Reasons(CSharpFrontend.Import(Files("using NUnit.Framework; public static class C { public static int F(int n) => n; }"), options)), Is.EqualTo(new[] { "PLY1007 'NUnit.Framework' is of the package 'NUnit', and packages are not read A.cs:1:7" }));
    Assert.That(Reasons(CSharpFrontend.Import(Files("public static class C { public static int F(int n) => m; }"), options)), Has.All.StartsWith("PLY1000 "));
    Assert.That(Reasons(CSharpFrontend.Import(Files("using System.Nowhere; public static class C { public static int F(int n) => n; }"), options)), Has.All.StartsWith("PLY1000 "));
    Assert.That(Reasons(CSharpFrontend.Import(Files("public static class C { public static int F(int n) => n + \"\" ; }"), options)), Has.All.StartsWith("PLY1000 "));
  }

  /// <summary>A using of all files that names nothing is left out, and what it was for is refused where it is used.</summary>
  [Test]
  public void AUsingOfAllFiles_IsLeftOutWhereItNamesNothing() {
    var options = new CSharpImportOptions { Packages = ["NUnit"], Usings = ["global::System", "global::NUnit.Framework"], Entries = ["C"] };
    Assert.That(Reasons(CSharpFrontend.Import(Files("public static class C { public static int F(int n) => Math.Abs(n); }"), options)), Is.Empty);
    Assert.That(Reasons(CSharpFrontend.Import(Files("public static class C { public static int F(int n) => Assert.Abs(n); }"), options)), Is.EqualTo(new[] { "PLY1007 'Assert' is of the package 'NUnit', and packages are not read A.cs:1:55" }));
  }

  /// <summary>The language version, the symbols and the leave for unsafe code are those of the options.</summary>
  [Test]
  public void TheOptionsOfAProject_Hold() {
    var file = new CSharpSource("A.cs", "public static class C { public static int F(int n) {\n#if ON\n return 1;\n#else\n return 2;\n#endif\n } }");
    Assert.That(IrInterpreter.Call(CSharpFrontend.Import([file with { Symbols = ["ON"] }], new CSharpImportOptions()).Module!, "F", [0]), Is.EqualTo(1));
    Assert.That(IrInterpreter.Call(CSharpFrontend.Import([file], new CSharpImportOptions { LanguageVersion = "7.3" }).Module!, "F", [0]), Is.EqualTo(2));
    Assert.That(Reasons(CSharpFrontend.Import(Files("namespace N; public static class C { public static int F(int n) => n; }"), new CSharpImportOptions { LanguageVersion = "9" })).Single(), Does.StartWith("PLY1000 CS8773"));
    Assert.That(Reasons(CSharpFrontend.Import(Files("public static unsafe class C { public static int F(int n) { int* p = &n; return *p; } }"), new CSharpImportOptions { AllowUnsafe = false })).First(), Does.StartWith("PLY1000 CS0227"));
    Assert.That(() => CSharpFrontend.Import([file], new CSharpImportOptions { LanguageVersion = "99" }), Throws.ArgumentException);
  }

  /// <summary>The sorts of Polypiler's own come along in the language version a project of .NET 8 has.</summary>
  [Test]
  public void ASort_IsImportedInAnOlderVersion()
    => Assert.That(Reasons(CSharpFrontend.Import(Files("public static class C { public static int F(int n) { var a = new[] { n, 5, 1 }; System.Array.Sort(a); return a[0]; } }"), new CSharpImportOptions { LanguageVersion = "12" })), Is.Empty);

}
