using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A captured variable that nothing writes once it has its value is captured by value and has no cell (#4983).</summary>
[TestFixture]
public sealed class CppCapturedValueTests {

  private static string Written(IrModule module) => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Written(string members) => Written(ImportCSharp($$"""
    using System; using System.Collections.Generic;
    public static class C {
      public enum E { A, B } public class O { public int V; } public struct P { public int A; }
      static int Ap(Func<int, int> g, int n) => g(n); static void Up(ref int x) { x += 5; } static void Set(out int x) { x = 5; }
      {{members}}
    }
    """));

  /// <summary>Equivalence classes: every kind of variable whose copy is a number, a reference or a function.</summary>
  [TestCase("public static int F(int n) { int d = n + 1; return Ap(x => x * d + n, 3); }", "ap([d, n](std::int32_t x) -> std::int32_t {", TestName = "a number and a parameter")]
  [TestCase("public static int F(bool b, int n) => Ap(x => b ? x : 1, n);", "[b](", TestName = "a truth value")]
  [TestCase("public static int F(char c, int n) => Ap(x => x + c, n);", "[c](", TestName = "a character")]
  [TestCase("public static int F(double d, int n) => Ap(x => d > 1.0 ? x : 1, n);", "[d](", TestName = "a floating-point number")]
  [TestCase("public static int F(E e, int n) => Ap(x => e == E.B ? x : 1, n);", "[e](", TestName = "an enumeration")]
  [TestCase("public static int F(O o, int n) => Ap(x => { o.V += x; return o.V; }, n);", "[o](", TestName = "an object")]
  [TestCase("public static int F(int n) { var a = new int[2]; Ap(x => { a[0] += x; return 1; }, n); return a[0]; }", "[a](", TestName = "an array both share")]
  [TestCase("public static int F(Func<int, int> g, int n) => Ap(x => g(x) + 1, n);", "[g](", TestName = "a parameter that is a function")]
  [TestCase("public static int F(int n) { int s = 0; foreach (var v in new int[] { 1, n }) s += Ap(x => x + v, 1); return s; }", "[v](", TestName = "an element of a loop")]
  [TestCase("static Func<int, int> M(int a) { Func<int, Func<int, int>> m = b => c => b * c; return m(a); } public static int F(int n) => M(n)(2);", "[b](", TestName = "a parameter of a closure")]
  public void AVariableNothingWrites_IsCapturedByValue(string members, string expected)
    => Assert.That(Written(members), Does.Contain(expected).And.Not.Contain("ply_cell_").And.Not.Contain("std::make_shared<std::int32_t>").And.Not.Contain("std::make_shared<std::shared_ptr"));

  /// <summary>Equivalence classes: every way a variable is written once the closure may have been made.</summary>
  [TestCase("int d = n; Func<int, int> g = x => x + d; d = 10; return Ap(g, n);", TestName = "assigned")]
  [TestCase("int d = n; Func<int, int> g = x => x + d; d++; return Ap(g, n);", TestName = "stepped")]
  [TestCase("int d = n; Func<int, int> g = x => x + d; int q = (d = 7) + 1; return Ap(g, n) + q;", TestName = "assigned in an expression")]
  [TestCase("int d = n; Func<int, int> g = x => { d += x; return d; }; return Ap(g, n) + d;", TestName = "written by the closure")]
  [TestCase("int d = n; Func<int, int> g = x => x + d; Up(ref d); return Ap(g, n);", TestName = "passed by reference")]
  [TestCase("Set(out int d); return Ap(x => x + d, n);", TestName = "given its value by reference")]
  [TestCase("int s = 0; for (int d = 0; d < 3; d++) s += Ap(x => x + d, n); return s;", TestName = "stepped by its loop")]
  [TestCase("int d; d = n; return Ap(x => x + d, n);", TestName = "declared without a value")]
  [TestCase("int r = 0; { int d = n; r += Ap(x => x + d, 1); } { int d = n; Func<int, int> g = x => x + d; d = 50; r += Ap(g, 1); } return r;", TestName = "another one of its name is written")]
  public void AVariableThatIsWritten_KeepsItsCell(string body) => Assert.That(Written($"public static int F(int n) {{ {body} }}"), Does.Contain("std::make_shared<std::int32_t>("));

  /// <summary>Equivalence classes: where a variable that the closure writes gets its value, if not from a declaration.</summary>
  [TestCase("public static int F(int n) => Ap(x => { n += x; return n; }, 1);", "auto ply_cell_n = std::make_shared<std::int32_t>(n);", TestName = "a written parameter")]
  [TestCase("public class T { public int R; public T(int n) { this.R = Ap(x => { n += x; return n; }, 1); } } public static int F(int n) => new T(n).R;", "auto ply_cell_n = std::make_shared<std::int32_t>(n);", TestName = "a written parameter of a constructor")]
  [TestCase("public static int F(int n) { Func<int, Func<int, int>> m = a => b => { a++; return a + b; }; return m(n)(1); }", "auto ply_cell_a = std::make_shared<std::int32_t>(a);", TestName = "a written parameter of a closure")]
  [TestCase("static IEnumerable<int> Q(int n) { yield return Ap(x => { n += x; return n; }, 1); } public static int F(int n) { int s = 0; foreach (var v in Q(n)) s += v; return s; }", "auto ply_cell_n = std::make_shared<std::int32_t>(ply_cap", TestName = "a written parameter of an iterator")]
  public void AParameterThatIsWritten_HasACell(string members, string expected) => Assert.That(Written(members), Does.Contain(expected));

  /// <summary>Equivalence classes: the elements of a list, a map and a sequence, read by the closure and written by it.</summary>
  [Test]
  public void AnElementOfALoop_HasACellWhereItIsWritten([Values] bool isWritten, [Values("list", "map", "sequence")] string kind) {
    var (e, v, get) = (L("e", IrType.I32), L("v", IrType.I32), L("get", IrType.Function(IrType.I32)));
    var source = L("source", kind == "list" ? IrType.List(IrType.I32) : kind == "map" ? IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion) : IrType.Sequence(IrType.I32, true));
    IrStmt[] writes = isWritten ? [new IrAssign(e, I(1)), .. kind == "map" ? [new IrAssign(v, I(2))] : Array.Empty<IrStmt>()] : [];
    IrExpr read = kind == "map" ? Bin(IrBinaryOp.Xor, R(e), R(v)) : R(e);
    var body = Block(new IrDeclare(get, IrLambda.Of([], IrType.I32, [], Block([.. writes, new IrReturn(read)]))), new IrReturn(new IrInvoke(IrType.I32, R(get), [])));
    IrStmt loop = kind == "sequence" ? new IrForEachSequence(e, R(source), body) : new IrForEachCollection(R(source), EnumerationMode.Live, e, kind == "map" ? v : null, body);
    var code = Written(new IrModule("m", [Function("f", IrType.I32, [source], loop, new IrReturn(I(0)))]));
    Assert.That(code, isWritten ? Does.Contain("auto e = std::make_shared<std::int32_t>(").And.Contain(kind == "map" ? "auto v = std::make_shared<std::int32_t>(" : "(*e) = 1;") : Does.Contain(kind == "map" ? "[e, v]()" : "[e]()").And.Not.Contain("std::make_shared"));
  }

  /// <summary>Equivalence classes: what is costly to copy, or has content of its own.</summary>
  [TestCase("string t = \"ab\" + n; return Ap(x => t.Length + x, n);", "auto t = std::make_shared<std::", TestName = "a text")]
  [TestCase("P p = new P(); p.A = n; return Ap(x => p.A + x, n);", "auto p = std::make_shared<", TestName = "a struct")]
  [TestCase("Func<int, int> g = x => x + n; Ap(g, 1); return Ap(x => g(x), n);", "auto g = std::make_shared<std::function<", TestName = "a function in a variable")]
  public void AVariableThatIsCostlyToCopy_KeepsItsCell(string body, string expected) => Assert.That(Written($"public static int F(int n) {{ {body} }}"), Does.Contain(expected));

  private const string Program = """
    using System;
    using System.Collections.Generic;
    using System.Linq;
    public static class Rec {
      public enum Kind { A, B, C }
      public class Box { public int V; public Func<int, int> G; public Box(int n, int[] a) { int k = n + 1; this.G = x => x + k + a[0] + this.V; this.V = 7; } public Func<int, int> Get(int n) => x => x * n + this.V; }
      public class Part : IDisposable { public int V; public Part(int v) { this.V = v; } public void Dispose() { this.V = -1; } }
      static int Ap(Func<int, int> g, int n) => g(n);
      static int Twice(Func<int, int> g, int n) { Func<int, int> h = x => g(x) + g(x + 1); return h(n); }
      static void Up(ref int x) { x += 5; }
      static IEnumerable<int> Sequence(int n) { for (int i = 0; i < 3; i++) yield return i * n; }
      static IEnumerable<int> Scaled(int n, int[] a) { Func<int, int> g = x => x * n + a[0]; for (int i = 0; i < 3; i++) yield return g(i); }
      public static int Read(int n) { int d = n + 1; return Ap(x => x * d + n, 3); }
      public static int Late(int n) { int d = n; Func<int, int> g = x => x + d; d = 10; return Ap(g, n); }
      public static int Stepped(int n) { int d = n; Func<int, int> g = x => x + d; d++; return Ap(g, n); }
      public static int Bound(int n) { int d = n; Func<int, int> g = x => x + d; int q = (d = 7) + 1; return Ap(g, n) + q; }
      public static int Inner(int n) { int d = n; Func<int, int> g = x => { d += x; return d; }; return Ap(g, n) + Ap(g, 1) * 10 + d * 100; }
      public static int Referred(int n) { int d = n; Func<int, int> g = x => x + d; Up(ref d); return Ap(g, n); }
      public static int Counted(int n) { var fs = new List<Func<int>>(); for (int i = 0; i < 3; i++) fs.Add(() => i + n); int s = 0; foreach (var g in fs) s = s * 7 + g(); return s; }
      public static int Elements(int n) { var fs = new List<Func<int>>(); foreach (var x in Sequence(n)) fs.Add(() => x + n); int s = 0; foreach (var g in fs) s = s * 7 + g(); return s; }
      public static int Entries(int n) { var fs = new List<Func<int>>(); var m = new Dictionary<int, int>(); m[1] = n; m[2] = 5; foreach (var e in m) fs.Add(() => e.Key * 10 + e.Value); int s = 0; foreach (var g in fs) s = s * 7 + g(); return s; }
      public static int Kinds(int n) { bool b = n > 2; char c = (char)(65 + n); Kind e = n > 1 ? Kind.C : Kind.B; double d = n / 2.0; long l = n * 3L; byte y = (byte)(n + 250); var o = new Part(n); var a = new int[] { n, 2 }; Func<int, int> g = x => { a[0]++; o.V += 2; return (b ? 1 : 2) + c + (int)e + (int)(d * 4) + (int)l + y + o.V + a[0] + x; }; return g(1) + g(2) * 3 + a[0] + o.V; }
      public static int Functions(int n) => Twice(x => x * n, 3);
      public static int MissingFunction(int n) { try { return Twice(n > 2 ? null : x => x * n, 3); } catch (NullReferenceException) { return -3; } }
      public static int MissingObject(int n) { Part o = n > 2 ? null : new Part(n); Func<int> g = () => o.V; try { return g(); } catch (NullReferenceException) { return -3; } }
      public static int MissingArray(int n) { int[] a = n > 2 ? null : new int[] { n }; Func<int> g = () => a == null ? -1 : a[0]; return g(); }
      public static int OutOfRange(int n) { int[] a = { 4, 5, 6 }; Func<int> g = () => a[n]; try { return g(); } catch (IndexOutOfRangeException) { return -3; } }
      public static int Texts(int n) { string t = "ab" + n; Func<int> g = () => t.Length + t[2]; return g(); }
      public static int Lists(int n) { var l = new List<int>(); Action<int> add = x => l.Add(x); add(n); add(5); return l.Count * 100 + l.Sum(); }
      public static int Parameters(int n) { Func<int, Func<int, int>> m = a => b => a * 10 + b + n; return m(3)(4) + m(n)(1); }
      public static int WrittenParameters(int n) { Func<int, Func<int, int>> m = a => b => { a++; return a * 10 + b + n; }; var q = m(3); return q(4) + q(1); }
      public static int Constructors(int n) { var a = new int[] { n }; var t = new Box(n, a); a[0] = 3; return t.G(2); }
      public static int Methods(int n) { var t = new Box(n, new int[1]); var g = t.Get(n); int r = g(2); t.V++; return r * 100 + g(2); }
      public static int OfOneName(int n) { int r = 0; { int d = n; r += Ap(x => x + d, 1); } { int d = n; Func<int, int> g = x => x + d; d = 50; r += Ap(g, 1); } return r; }
      public static int Used(int n) { Func<int> g; int r; using (var x = new Part(n)) { g = () => x.V; r = g(); } return r * 10 + g(); }
      public static int Replaced(int n) { int[] a = { n }; Func<int> g = () => a[0]; a = new int[] { 8 }; return g(); }
      public static int Sequences(int n) { var a = new int[] { 2 }; var q = Scaled(n, a); a[0] = 3; int s = 0; foreach (var x in q) s = s * 5 + x; return s; }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 4.</summary>
  private const string Values = """
    Read: 3 7 11 15 19
    Late: 10 11 12 13 14
    Stepped: 1 3 5 7 9
    Bound: 15 16 17 18 19
    Inner: 110 332 554 776 998
    Referred: 5 7 9 11 13
    Counted: 171 228 285 342 399
    Elements: 0 66 132 198 264
    Entries: 95 102 109 116 123
    Kinds: 1306 1344 1386 1420 1458
    Functions: 0 7 14 21 28
    MissingFunction: 0 7 14 -3 -3
    MissingObject: 0 1 2 -3 -3
    MissingArray: 0 1 2 -1 -1
    OutOfRange: 4 5 6 -3 -3
    Texts: 51 52 53 54 55
    Lists: 205 206 207 208 209
    Parameters: 35 47 59 71 83
    WrittenParameters: 95 97 99 101 103
    Constructors: 13 14 15 16 17
    Methods: 708 910 1112 1314 1516
    OfOneName: 52 53 54 55 56
    Used: -1 9 19 29 39
    Replaced: 8 8 8 8 8
    Sequences: 93 100 107 114 121
    """;

  /// <summary>The values of .NET, by the interpreter and by C++ under the sanitizers.</summary>
  [Test, Category("Slow")]
  public void CapturedVariables_GiveTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "rec", Values, [.. Enumerable.Range(0, 5)], standard);

}
