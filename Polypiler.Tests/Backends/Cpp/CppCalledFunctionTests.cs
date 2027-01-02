using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A local function that is only called is a closure of its own type, which a compiler puts in the place of the call (#4982).</summary>
[TestFixture]
public sealed class CppCalledFunctionTests {

  private const string Cell = "std::make_shared<std::function<";

  private const string Test = "ply_nonnull_fn(";

  private static string Written(IrModule module) => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Written(string body) => Written(ImportCSharp($"using System; using System.Collections.Generic; public static class C {{ static int Ap(Func<int, int> g, int n) => g == null ? 0 : n; public static int F(int n) {{ {body} }} }}"));

  /// <summary>Equivalence classes: a local function and a lambda, called by the function, by another closure and by one that calls itself.</summary>
  [TestCase("int s = 0; void Add(int k) { s += k; } for (int i = 0; i < 3; i++) Add(n + i); return s;", "  const auto add = [s](std::int32_t k) -> void {\n    (*s) += ", TestName = "a local function")]
  [TestCase("Func<int, int> g = x => x + n; return g(3);", "  const auto g = [n](std::int32_t x) -> std::int32_t {\n", TestName = "a lambda")]
  [TestCase("int A(int k) => k + n; int B(int k) => A(k) * 2; return B(3);", "  const auto b = [a](std::int32_t k) -> std::int32_t {\n", TestName = "called by another one")]
  [TestCase("int B(int k) => A(k) * 2; int A(int k) => k + n; return B(3);", "  const auto b = [a](std::int32_t k) -> std::int32_t {\n", TestName = "behind the one that calls it")]
  [TestCase("int A(int k) => k + n; int G(int k) => k <= 0 ? A(1) : G(k - 1) + A(k); return G(n);", "  const auto g = [a](const auto& self, std::int32_t k) -> std::int32_t {\n", TestName = "called by one that calls itself")]
  [TestCase("int G(int k) => k <= 0 ? 1 : G(k - 1); int A(int k) => G(k) + 1; return A(n);", "  const auto a = [g](std::int32_t k) -> std::int32_t {\n    return static_cast<std::int32_t>(static_cast<std::uint32_t>(g(g, k))", TestName = "calling one that calls itself")]
  [TestCase("int A(int k) => k + n; return n;", "  [[maybe_unused]] const auto a = ", TestName = "never called")]
  [TestCase("Func<int, int> a = null; Func<int, int> b = x => a(x) + 1; int c = n * 2; a = x => x + c; return b(n);", "  const auto b = [a](std::int32_t x) -> std::int32_t {\n", TestName = "made before the one it calls and what that one captures")]
  public void AFunctionThatIsOnlyCalled_IsAClosure(string body, string expected)
    => Assert.That(Written(body), Does.Contain(expected).And.Not.Contain("std::function<std::int32_t(std::int32_t)> ").And.Not.Contain(Cell).And.Not.Contain(Test));

  /// <summary>Equivalence classes: a function that is a value too, held in a variable or in a cell, has its value before every call.</summary>
  [TestCase("int G(int k) => k + n; return G(n) + Ap(G, n);", "g(n)", TestName = "a value of its function")]
  [TestCase("int G(int k) => k + n; Func<int, int> h = x => G(x) + Ap(G, x); return h(n);", "(*g)(x)", TestName = "a value of a closure")]
  [TestCase("Func<int, int> g = x => x + n; return g == null ? 1 : g(3);", "g(3)", TestName = "compared with null")]
  public void AFunctionThatIsAValueToo_IsCalledWithoutATest(string body, string expected)
    => Assert.That(Written(body), Does.Contain(expected).And.Contain("std::function<std::int32_t(std::int32_t)>").And.Not.Contain(Test));

  /// <summary>Boundaries: two values, a call before the value, another variable of the name, and no lambda.</summary>
  [TestCase("Func<int, int> g = x => x + 1; int r = g(n); if (r > 9) g = null; return r + g(n);", TestName = "given a function and null")]
  [TestCase("Func<int, int> g = null; int r = Ap(g, 1); if (n > 1) r = g(n); g = x => x + 1; return r + g(n);", TestName = "called before its value")]
  [TestCase("Func<int, int> g = null; Func<int> h = () => g(n); int r = n > 2 ? h() : 0; g = x => x + 5; return r + h();", TestName = "called by another one before its value")]
  [TestCase("int s = 0; foreach (var g in new List<Func<int, int>>()) s += g(n); { Func<int, int> g = x => x + n; s += g(1); } return s;", TestName = "another variable of its name")]
  [TestCase("Func<int, int> g = null; if (n > 1) g = x => x + 1; return g(n);", TestName = "given its value in an inner block")]
  public void AnyOtherFunction_IsTested(string body) => Assert.That(Written(body), Does.Contain(Test));

  /// <summary>Boundary: a closure that holds 16 variables is copied into another one, one that holds 17 is shared.</summary>
  [TestCase(16, false)]
  [TestCase(17, true)]
  public void AFunctionThatHoldsMany_IsShared(int count, bool isShared) {
    var (locals, sum) = (string.Concat(Enumerable.Range(0, count).Select(i => $"int v{i} = n + {i}; ")), string.Join(" + ", Enumerable.Range(0, count).Select(i => $"v{i}")));
    var code = Written($"{locals} int G(int k) => k + {sum}; int H(int k) => G(k) + 1; return H(n);");
    Assert.That(code, isShared ? Does.Contain(Cell).And.Contain("(*g)(k)") : Does.Contain("const auto g = [").And.Contain("const auto h = [g]").And.Not.Contain(Cell));
    Assert.That(code, Does.Not.Contain(Test));
  }

  private const string Program = """
    using System;
    using System.Collections.Generic;
    using System.Linq;
    public static class Rec {
      public class Meter { int v; public Meter(int n) { int G(int k) { this.v++; return k + n; } this.v += G(n); } public int Run(int n) { int G(int k) { this.v++; return k + this.v; } return G(n) * 10 + G(1); } }
      static int Ap(Func<int, int> g, int n) => g(n);
      static IEnumerable<int> Sequence(int n) { int c = 0; int G(int k) { c += k; return c + n; } for (int i = 0; i < 4; i++) yield return G(i); }
      public static int Added(int n) { int s = 0; void Add(int k) { s += k; } for (int i = 0; i < 3; i++) Add(n + i); return s; }
      public static int Chained(int n) { int s = 0; int A(int k) { s++; return k + n; } int B(int k) => A(k) * 2 + A(k + 1); int C(int k) => B(k) + A(s); return C(n) * 100 + s; }
      public static int Behind(int n) { int C(int k) => B(k) + 1; int B(int k) => A(k) * 2; int A(int k) => k + n; return C(3); }
      public static int Mixed(int n) { int A(int k) => k + n; int G(int k) => k <= 0 ? A(1) : G(k - 1) + A(k); int H(int k) => G(k) + A(k); return H(n + 1); }
      public static int Valued(int n) { int s = 1; int G(int k) { s++; return k * s; } return G(n) + Ap(G, n) * 10 + G(2) * 100; }
      public static int ValuedInside(int n) { int s = 1; int G(int k) { s++; return k * s; } Func<int, int> h = x => G(x) + Ap(G, x); return h(n) + h(2) * 10; }
      public static int Replaced(int n) { Func<int, int> g = x => x + 1; int r = g(n); g = x => x * 3; return r * 10 + g(n); }
      public static int Early(int n) { Func<int, int> g = null; Func<int> h = () => g(n); int r = 0; try { if (n > 2) r = h(); } catch (NullReferenceException) { r = -7; } g = x => x + 5; return r * 100 + h(); }
      public static int Later(int n) { Func<int, int> a = null; Func<int, int> b = x => a(x) + 1; int c = n * 2; a = x => x + c; c++; return b(n); }
      public static int Thrown(int n) { int[] a = { 1, 2, 3 }; int G(int k) => a[k] * 2; try { return G(n); } catch (IndexOutOfRangeException) { return -1; } }
      public static int Ordered(int n) { int s = 0; int N() { s++; if (s > n) throw new InvalidOperationException("x"); return s; } int G(int a, int b) { s += 10; return a * 10 + b; } try { return G(N(), N()); } catch (InvalidOperationException) { return -s; } }
      public static int OfOneName(int n) { int s = 0; if (n > 1) { int G(int k) => k + 1; s = G(n); } else { int G(int k) => k + n; s = Ap(G, n) + G(1); } return s; }
      public static int Nested(int n) { int G(int k) { int H(int m) => m + k + n; int I(int m) => H(m) * 2; return I(k) + H(1); } return G(n) + G(4); }
      public static int Looped(int n) { var fs = new List<Func<int>>(); for (int i = 0; i < 4; i++) { int j = i * n; int G() => j + 1; fs.Add(() => G() + j); } int s = 0; foreach (var g in fs) s = s * 7 + g(); return s; }
      public static int Sequences(int n) { int s = 0; foreach (var x in Sequence(n)) s = s * 5 + x; return s; }
      public static int Methods(int n) => new Meter(n).Run(n + 1);
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 4.</summary>
  private const string Values = """
    Added: 3 6 9 12 15
    Chained: 303 1003 1703 2403 3103
    Behind: 7 9 11 13 15
    Mixed: 3 10 20 33 49
    Valued: 800 832 864 896 928
    ValuedInside: 180 185 190 195 200
    Replaced: 10 23 36 49 62
    Early: 5 6 7 -692 -691
    Later: 2 5 8 11 14
    Thrown: 2 4 6 -1 -1
    Ordered: -1 -2 12 12 12
    OfOneName: 1 4 3 4 5
    Nested: 22 33 44 55 66
    Looped: 400 532 664 796 928
    Sequences: 46 202 358 514 670
    Methods: 23 55 87 119 151
    """;

  /// <summary>The values of .NET, by the interpreter and by C++ under the sanitizers.</summary>
  [Test, Category("Slow")]
  public void CalledFunctions_GiveTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "rec", Values, [.. Enumerable.Range(0, 5)], standard);

  /// <summary>The functions of a key schedule in JavaScript, of which one refills what another one gives: the values of node.</summary>
  [Test, Category("Slow")]
  public void NestedFunctionsOfJavaScript_GiveTheValuesOfNode() {
    var module = JavaScriptFrontend.Import("rec.mjs", """
      export function batch(n) { const buf = [0, 0]; let cnt = 2; function next() { if (cnt >= 2) { refill(); cnt = 0; } return buf[cnt++]; } let st = n; function refill() { st = (st * 5 + 1) & 255; buf[0] = st; st = (st * 5 + 1) & 255; buf[1] = st; } refill(); let h = 0; for (let i = 0; i < 5; i++) h = h * 3 + next(); return h; }
      export function mixed(n) { const a = new Uint32Array(4); const mix = (i, v) => { a[i] = (a[i] + v) >>> 0; }; for (let i = 0; i < 8; i++) mix(i & 3, i * n); return a[0] + a[1] * 3 + a[3]; }
      """).Module!;
    Assert.That(Written(module), Does.Contain("const auto refill = [").And.Contain("const auto mix = [").And.Not.Contain("std::function<"));
    var output = CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, """
      #include "rec.hpp"
      #include <iostream>

      int main() {
        for (int n = 0; n < 5; ++n)
          std::cout << rec::batch(n) << ' ' << rec::mixed(n) << '\n';
      }
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd(), Is.EqualTo("""
      7113 0
      13926 32
      6915 64
      20640 96
      6717 128
      """.ReplaceLineEndings("\n")));
  }

}
