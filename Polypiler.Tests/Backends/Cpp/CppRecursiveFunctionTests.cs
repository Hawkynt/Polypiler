using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A local function that calls itself is given itself with every call and owns nothing that owns it (#4952).</summary>
[TestFixture]
public sealed class CppRecursiveFunctionTests {

  private const string Cell = "std::make_shared<std::function<";

  private static string Written(IrModule module) => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Written(string members) => Written(ImportCSharp($"using System; using System.Collections.Generic; public static class C {{ static int Ap(Func<int, int> g, int n) => g(n); {members} }}"));

  [Test]
  public void AFunctionThatCallsItself_IsGivenItself() {
    var code = Written("public static int F(int n) { int d = 0; int Fib(int k) { d++; return k < 2 ? k : Fib(k - 1); } return Fib(n) + d; }");
    Assert.That(code, Does.Contain("  const auto fib = [d](const auto& self, std::int32_t k) -> std::int32_t {\n").And.Contain(": self(self, ").And.Contain("fib(fib, n)"));
    Assert.That(code, Does.Not.Contain(Cell));
  }

  [Test]
  public void FunctionsThatCallEachOther_AreGivenAllOfThem() {
    var code = Written("public static bool F(int n) { bool Even(int k) => k == 0 || Odd(k - 1); bool Odd(int k) => k != 0 && Even(k - 1); return Even(n); }");
    Assert.That(code, Does.Contain("[](const auto& odd_self, const auto& even_self, std::int32_t k) -> bool {").And.Contain("return even(odd, even, n);").And.Not.Contain(Cell));
  }

  /// <summary>Equivalence classes: the function as a value, in a closure, and in a closure that calls it.</summary>
  [TestCase("int G(int k) => k <= 0 ? 1 : G(k - 1); return Ap(G, n);", "std::function<std::int32_t(std::int32_t)>([g](std::int32_t ply_p1) { return g(g, ply_p1); })", TestName = "given to a function")]
  [TestCase("int G(int k) => k <= 0 ? 1 : G(k - 1); return Ap(x => G(x) + 1, n);", "[g](std::int32_t x) -> std::int32_t {", TestName = "called by a closure")]
  [TestCase("int G(int k) => k <= 0 ? 1 : Ap(x => G(x), k - 1); return G(n);", "[self](std::int32_t x) -> std::int32_t {", TestName = "called by a closure of its own")]
  [TestCase("int A(int k) => k <= 0 ? 1 : B(k - 1); int B(int k) => k <= 0 ? 2 : A(k - 1); return Ap(x => A(x) + B(x), n);", "[b, a](std::int32_t x) -> std::int32_t {", TestName = "a closure that calls two")]
  [TestCase("int G(int k) => k <= 0 ? 1 : G(k - 1); return n;", "[[maybe_unused]] const auto g = ", TestName = "never called")]
  [TestCase("Func<int, int> g = null; g = x => x <= 0 ? n : g(x - 1); return g(n);", "const auto g = [ply_cell_n](const auto& self, ", TestName = "a lambda in a variable")]
  [TestCase("Func<int, int> a = null, b = null; a = x => x <= 0 ? 1 : b(x - 1); int c = n * 2; b = x => x <= 0 ? c : a(x - 1); return a(n);", "const auto b = [c](const auto& a_self, const auto& b_self, ", TestName = "a variable declared between two")]
  public void EveryUse_ReachesTheFunction(string body, string expected) => Assert.That(Written($"public static int F(int n) {{ {body} }}"), Does.Contain(expected).And.Not.Contain(Cell));

  /// <summary>Equivalence classes: where the function stands, and a name that is taken.</summary>
  [TestCase("public class T { public int V; public T(int n) { int G(int k) => k <= 0 ? n : G(k - 1); this.V = G(n); } } public static int F(int n) => new T(n).V;", "const auto g = [ply_cell_n](const auto& self, ", TestName = "in a constructor")]
  [TestCase("public class T { public int V; public int M(int n) { int G(int k) => k <= 0 ? this.V : G(k - 1); return G(n); } } public static int F(int n) => new T().M(n);", "const auto g = [this](const auto& self, ", TestName = "in a method")]
  [TestCase("public static int F(int n) { int H(int k) => k <= 0 ? G(2) : H(k - 1) + G(k); int G(int k) => k <= 0 ? 1 : G(k - 1); return H(n); }", "const auto h = [g](const auto& self, ", TestName = "calling another one that calls itself")]
  [TestCase("static int Of(Func<int[], int, int> g, int[] a) => g(a, 0); public static int F(int n) { int G(int[] a, int i) => i >= a.Length ? 0 : a[i]++ + G(a, i + 1); return Of(G, new int[] { n, 2 }); }", "[g](std::shared_ptr<std::vector<std::int32_t>> ply_p1, std::int32_t ply_p2) { return g(g, ply_p1, ply_p2); }", TestName = "given an array it writes")]
  [TestCase("public static int F(int n) { int G(int self) => self <= 0 ? 1 : G(self - 1); return G(n); }", "const auto g = [](const auto& self_2, std::int32_t self) -> std::int32_t {", TestName = "a parameter named self")]
  public void EveryPlace_HasTheForm(string members, string expected) => Assert.That(Written(members), Does.Contain(expected).And.Not.Contain(Cell));

  /// <summary>Boundaries: functions that may be called before they have a value, a variable with two values, and one that equals another one keep the cell.</summary>
  [TestCase("Func<int, int> g = null; g = x => x <= 0 ? n : g(x - 1); int r = g(n); g = null; return r;", TestName = "assigned twice")]
  [TestCase("Func<int, int> a = null, b = null; a = x => x <= 0 ? 1 : b(x - 1); int r = a(n); b = x => x <= 0 ? 2 : a(x - 1); return r;", TestName = "called before the other one has a value")]
  [TestCase("Func<int, int> a = null, b = null; Func<int, int> h = y => a(y); a = x => x <= 0 ? 1 : b(x - 1); int c = n * 2; b = x => x <= 0 ? c : a(x - 1); return h(n);", TestName = "named before a variable one captures")]
  [TestCase("int s = 0; var fs = new List<Func<int, int>>(); { int G(int k) => k <= 0 ? n : G(k - 1); fs.Add(G); } foreach (var G in fs) s += G(n); return s;", TestName = "another variable of its name")]
  [TestCase("if (n > 1) { int A(int k) => k <= 0 ? n : B(k - 1); int B(int k) => A(k); return A(n); } else { int B(int k) => k <= 0 ? n : B(k - 1); Func<int, int> A = x => x; A = x => B(x); return A(n); }", TestName = "two of one name, one assigned twice")]
  public void AnyOtherFunction_StaysInItsCell(string body) => Assert.That(Written($"public static int F(int n) {{ {body} }}"), Does.Contain(Cell).And.Not.Contain("self"));

  /// <summary>A function of the IR that calls itself, and a use of what it returns by a member template of the C++ type.</summary>
  private static IrModule Counting(IrType type, IrExpr zero, Func<IrExpr, IrExpr> next, Func<IrExpr, IrExpr> number) {
    var (k, n) = (L("k", IrType.I32), L("n", IrType.I32));
    var g = L("g", IrType.Function(new IrFunctionType([IrType.I32], type)));
    var before = new IrInvoke(type, R(g), [Bin(IrBinaryOp.Subtract, R(k), I(1))]);
    var lambda = IrLambda.Of([k], type, [], Block(new IrIf(Bin(IrBinaryOp.LessOrEqual, R(k), I(0)), Block(new IrReturn(zero)), null), new IrReturn(next(before))));
    return new IrModule("count", [Function("f", IrType.I32, [n], new IrDeclare(g, null), new IrAssign(g, lambda), new IrReturn(number(new IrInvoke(type, R(g), [R(n)]))))]);
  }

  private static IrModule Fitted() {
    static IrExpr Fit(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Trap);
    return Counting(IrType.BigInt, new IrBigConst(5), value => new IrConvert(IrType.BigInt, Bin(IrBinaryOp.Add, Fit(value), I(2)), IrConversion.Wrap), Fit);
  }

  private static IrModule Held() {
    static IrExpr Hold(IrExpr value) => new IrVariantValue(value, IrVariantTag.I32);
    return Counting(IrType.Variant, new IrVariantOf(IrVariantTag.I32, I(5)), value => new IrVariantOf(IrVariantTag.I32, Bin(IrBinaryOp.Add, Hold(value), I(2))), Hold);
  }

  /// <summary>Equivalence classes: a member template is called on a value of a type C++ knows, not on one that waits for that of <c>self</c>.</summary>
  [Test]
  public void AMemberTemplateOfTheResult_IsCalledOnItsType() {
    Assert.That(Written(Fitted()), Does.Contain("PlyBigInt(self(self, ").And.Contain("PlyBigInt(g(g, n)).fit<std::int32_t>()"));
    Assert.That(Written(Held()), Does.Contain("PlyVariant(self(self, ").And.Contain("PlyVariant(g(g, n)).as<"));
  }

  /// <summary>Equivalence classes: a value of any other origin has its type already.</summary>
  [Test]
  public void AMemberTemplateOfAnyOtherValue_IsCalledOnTheValue() {
    var (a, h) = (L("a", IrType.BigInt), L("h", IrType.Function(new IrFunctionType([IrType.I32], IrType.BigInt))));
    static IrExpr Fit(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Trap);
    var code = Written(new IrModule("fit", [Function("f", IrType.I32, [a, h], new IrReturn(Bin(IrBinaryOp.Xor, Fit(R(a)), Fit(new IrInvoke(IrType.BigInt, R(h), [I(1)])))))]));
    Assert.That(code, Does.Contain("a.fit<std::int32_t>()").And.Contain("ply_nonnull_fn(h)(1).fit<std::int32_t>()"));
  }

  /// <summary>The same, compiled: the value is the one counted by hand, 5 and two for each call.</summary>
  [Test, Category("Slow")]
  public void AMemberTemplateOfTheResult_Compiles([Values] bool isBig, [Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    Assert.That(CompileAndRun(Legalize(isBig ? Fitted() : Held(), profile), profile, "#include \"count.hpp\"\n#include <iostream>\nint main() { std::cout << count::f(0) << ' ' << count::f(3); }\n"), Is.EqualTo("5 11"));
  }

  private const string Program = """
    using System;
    using System.Collections.Generic;
    using System.Linq;
    public static class Rec {
      public class Node { public Node L, R; public int V; }
      public class Holder { public Func<int, int> F; }
      public struct Pair { public int A, B; }
      public class Meter { int v; public Meter(int n) { int G(int k) { this.v++; return k <= 0 ? n : G(k - 1) + this.v; } this.v = G(n); } public int Run(int n) { bool E(int k) => k <= 0 ? this.v > 2 : O(k - 1); bool O(int k) { this.v++; return k <= 0 ? this.v > 5 : E(k - 1); } Func<int, bool> q = E; return (q(n) ? 1000 : 0) + (O(n) ? 500 : 0) + this.v; } }
      static int Call(Func<int, int> g, int n) => g(n) + g(n + 1);
      static Func<int, int> Make(int q) { int c = q; int G(int k) { c++; return k <= 0 ? c : G(k - 1) + 1; } return G; }
      static Func<int, int> MakeTwo(int q) { int A(int k) => k <= 0 ? q : B(k - 1) + 1; int B(int k) => k <= 0 ? q * 2 : A(k - 1) + 2; return B; }
      static IEnumerable<int> Sequence(int n) { int G(int k) => k <= 0 ? n : G(k - 1) + 1; for (int i = 0; i < 3; i++) yield return G(i); }
      public static int Counted(int n) { int d = 0; int Fib(int k) { d++; return k < 2 ? k : Fib(k - 1) + Fib(k - 2); } int r = Fib(n + 3); return r * 100 + d; }
      public static int TwoFunctions(int n) { int d = 0; bool Even(int k) { d++; return k == 0 || Odd(k - 1); } bool Odd(int k) { d += 10; return k != 0 && Even(k - 1); } return (Even(n) ? 1000 : 0) + d; }
      public static int ThreeFunctions(int n) { int A(int k) => k <= 0 ? 1 : B(k - 1) + 1; int B(int k) => k <= 0 ? 2 : C(k - 1) * 2; int C(int k) => k <= 0 ? 3 : A(k - 1) + B(k - 2); return A(n + 4) * 100 + C(n); }
      public static int Returned(int n) { var a = Make(n); var b = Make(5); return a(n) * 100 + b(2) + a(0); }
      public static int TwoReturned(int n) => MakeTwo(n)(n + 1);
      public static int Passed(int n) { int s = 3; int G(int k) => k <= 0 ? s : G(k - 1) + k; s++; return Call(G, n); }
      public static int Stored(int n) { var h = new Holder(); int G(int k) => k <= 0 ? n : G(k - 1) + k; h.F = G; return h.F(n + 2); }
      public static int Listed(int n) { var fs = new List<Func<int, int>>(); for (int i = 0; i < 3; i++) { int j = i; int G(int k) => k <= 0 ? j : G(k - 1) + 10; fs.Add(G); } int s = 0; foreach (var g in fs) s = s * 7 + g(n); return s; }
      public static int Chosen(int n) { int G(int k) => k <= 0 ? 1 : G(k - 1) * 2; int H(int k) => k <= 0 ? 2 : H(k - 1) + 3; Func<int, int> c = n % 2 == 0 ? G : H; return c(n); }
      public static int InsideAClosure(int n) { int t = 0; int G(int k) { Func<int, int> h = x => x <= 0 ? 7 : G(x - 1) + x; t++; return k > 9 ? 1 : h(k); } return G(n) * 100 + t; }
      public static int Nested(int n) { int A(int k) { int B(int m) { int C(int q) => q <= 0 ? k + m : (q % 2 == 0 ? B(q - 1) : C(q - 1) + (k > 0 ? A(k - 1) : 1)); return m <= 0 ? k : C(m - 1); } return B(k); } return A(n); }
      public static int CallsAnother(int n) { int P(int k) => H(k) + 1; int H(int k) => k <= 0 ? G(2) : H(k - 1) + G(k); int G(int k) => k <= 0 ? n : G(k - 1) * 2; return P(n); }
      public static int OfOneName(int n) { int s = 0; if (n > 1) { int G(int k) => k <= 0 ? n : G(k - 1) + 3; s = G(n); } else { int G(int k) => k <= 0 ? 7 : G(k - 1) + 1; s = G(n); } return s; }
      public static int Permuted(int n) { var o = new List<int>(); void P(int[] a, int i) { if (i == a.Length) { o.Add(a[0] * 10 + a[a.Length - 1]); return; } for (int j = i; j < a.Length; j++) { (a[i], a[j]) = (a[j], a[i]); P(a, i + 1); (a[i], a[j]) = (a[j], a[i]); } } P(new[] { 1, 2, n }, 0); int h = 0; foreach (var x in o) h = h * 7 + x; return h; }
      public static int Arrays(int n) { int[] M(int k) { if (k <= 0) return new[] { 1 }; var p = M(k - 1); var r = new int[p.Length + 1]; for (int i = 0; i < p.Length; i++) { r[i] += p[i]; r[i + 1] += p[i]; } return r; } var q = M(n + 2); return q.Sum() * 100 + q[1]; }
      public static int Missing(int n) { int S(int[] a, int i) => a == null ? -1 : i >= a.Length ? 0 : a[i] + S(a, i + 1); return S(new[] { 1, n, 3 }, 0) * 10 + S(null, 0); }
      public static int Texts(int n) { string S(int k) => k <= 0 ? "a" : S(k - 1) + "b" + S(k - 2); return S(n + 1).Length; }
      public static int Remembered(int n) { var memo = new Dictionary<int, long>(); long F(int k) { if (k < 2) return k; if (memo.TryGetValue(k, out var v)) return v; var r = F(k - 1) + F(k - 2); memo[k] = r; return r; } return (int)(F(n + 20) % 100000) + memo.Count; }
      public static int Structs(int n) { Pair G(Pair p, int k) { p.A += k; p.B += p.A; return k <= 0 ? p : G(p, k - 1); } var s = new Pair(); s.A = 1; s.B = 2; var r = G(s, n); return r.A * 100 + r.B + s.A; }
      public static int Trees(int n) { Node B(int d) { if (d <= 0) return null; var x = new Node(); x.V = d; x.L = B(d - 1); x.R = B(d - 2); return x; } int S(Node x) => x == null ? 1 : x.V + 2 * S(x.L) + 3 * S(x.R); return S(B(n)); }
      public static int References(int n) { int G(int k, ref int c) { c += k; return k <= 0 ? c : G(k - 1, ref c); } int c = 1; return G(n, ref c) * 10 + c; }
      public static int Ordered(int n) { int c = 0; int N() { c++; return c; } int G(int a, int b) => a <= 0 ? b : G(a - N(), b * 3 + N()); return G(n + 2, N()); }
      public static int Sequences(int n) { int s = 0; foreach (var x in Sequence(n)) s = s * 5 + x; return s; }
      public static int Methods(int n) => new Meter(n).Run(n + 1);
      public static int Traps(int n) { int[] a = { 1, 2, 3 }; int G(int k) => k == n ? a[k] : G(k + 1); try { return G(0); } catch (IndexOutOfRangeException) { return -4; } }
      public static int Lambdas(int n) { Func<int, int> g = null; g = x => x <= 0 ? n : g(x - 1) + 2; return g(n + 1); }
      public static int DeclaredBetween(int n) { Func<int, int> a = null, b = null; a = x => x <= 0 ? 1 : b(x - 1) + 1; int c = n * 2; b = x => { c++; return x <= 0 ? c : a(x - 1) * 2; }; return a(n + 1) * 100 + c; }
      public static int NeverCalled(int n) { int G(int k) => k <= 0 ? 1 : G(k - 1); return n; }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 4.</summary>
  private const string Values = """
    Counted: 205 309 515 825 1341
    TwoFunctions: 1001 11 1012 22 1023
    ThreeFunctions: 1103 2703 2705 4313 10713
    Returned: 112 414 716 1018 1320
    TwoReturned: 2 5 7 12 12
    Passed: 9 12 17 24 33
    Stored: 3 7 12 18 25
    Listed: 9 579 1149 1719 2289
    Chosen: 1 5 4 11 16
    InsideAClosure: 701 802 1003 1304 1705
    Nested: 0 2 6 4 9
    CallsAnother: 1 7 21 55 137
    OfOneName: 7 8 8 12 16
    Permuted: 204780 222010 239240 256470 273700
    Arrays: 402 803 1604 3205 6406
    Missing: 39 49 59 69 79
    Texts: 3 5 9 15 25
    Remembered: 6784 10966 17732 28679 46391
    Structs: 104 207 414 727 1148
    Trees: 1 6 17 55 165
    References: 11 22 44 77 121
    Ordered: 6 23 23 23 23
    Sequences: 7 38 69 100 131
    Methods: 2 1506 1512 1520 1530
    Traps: 1 2 3 -4 -4
    Lambdas: 2 5 8 11 14
    DeclaredBetween: 201 303 1506 708 5111
    NeverCalled: 0 1 2 3 4
    """;

  /// <summary>The values of .NET, by the interpreter and by C++ under the sanitizers, one of which reports what is never freed.</summary>
  [Test, Category("Slow")]
  public void RecursiveFunctions_GiveTheValuesOfDotNetAndAreFreed([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "rec", Values, [.. Enumerable.Range(0, 5)], standard);

  /// <summary>The same for nested functions of a JavaScript module, by node.</summary>
  [Test, Category("Slow")]
  public void NestedFunctionsOfJavaScript_GiveTheValuesOfNode() {
    var module = JavaScriptFrontend.Import("rec.mjs", """
      export function counted(n) { let d = 0; function fib(k) { d++; return k < 2 ? k : fib(k - 1) + fib(k - 2); } const r = fib(n + 3); return r * 100 + d; }
      export function visited(n) { const order = []; const seen = new Set(); const g = [[1, 2], [3], [3, 4], [4], []]; function visit(u) { if (seen.has(u)) return; seen.add(u); for (const v of g[u]) visit(v); order.push(u); } for (let i = 0; i < 5; i++) visit((i + n) % 5); let h = 0; for (const x of order) h = h * 5 + x; return h; }
      export function both(n) { function even(k) { return k === 0 ? 1 : odd(k - 1); } function odd(k) { return k === 0 ? 0 : even(k - 1); } return even(n) * 10 + odd(n); }
      """).Module!;
    var output = CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, """
      #include "rec.hpp"
      #include <iostream>

      int main() {
        for (int n = 0; n < 5; ++n)
          std::cout << rec::counted(n) << ' ' << rec::visited(n) << ' ' << rec::both(n) << '\n';
      }
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd(), Is.EqualTo("""
      205 2910 10
      309 2910 1
      515 2930 10
      825 2910 1
      1341 2910 10
      """.ReplaceLineEndings("\n")));
  }

}
