using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A function value the module never leaves out is called without a test for <c>null</c> (#4993).</summary>
[TestFixture]
public sealed class CppSetFunctionTests {

  private const string Test = "ply_nonnull_fn(";

  private static string Written(IrModule module) => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Written(string members) => Written(ImportCSharp($"using System; using System.Collections.Generic; {members}"));

  private static string InClass(string members) => Written($"public static class C {{ {members} }}");

  /// <summary>Equivalence classes of what a parameter, a variable and a field are given: each is a function.</summary>
  [TestCase("static int Ap(Func<int, int> g, int n) => g(n); public static int F(int n) => Ap(x => x + n, 1) + Ap(x => x, 2);", "return g(n);", TestName = "a lambda at every call")]
  [TestCase("static int One(int x) => x + 1; static int Ap(Func<int, int> g, int n) => g(n); public static int F(int n) => Ap(One, n);", "return g(n);", TestName = "a function of the module")]
  [TestCase("static int In(Func<int, int> g, int n) => g(n); static int Ap(Func<int, int> g, int n) => In(g, n) + In(g, 1); public static int F(int n) => Ap(x => x + 1, n);", "return g(n);", TestName = "passed on")]
  [TestCase("static int Ap(Func<int, int> g, int n) => n <= 0 ? g(n) : Ap(g, n - 1); public static int F(int n) => Ap(x => x + 1, n);", "g(n)", TestName = "passed to itself")]
  [TestCase("static int Ap(Func<int, int> g, int n) => g(n); public static int F(int n) => Ap(n > 2 ? x => x + 1 : x => x * 2, n);", "return g(n);", TestName = "a choice of two")]
  [TestCase("static int Ap(Func<int, int> g, int n) => g(n); public static int F(int n) { int G(int k) => k + n; return Ap(G, n) + Ap(G, 1); }", "return g(n);", TestName = "a local function")]
  [TestCase("static int Ap(Func<int, int> g, int n) { Func<int, int> h = g; if (n > 1) h = x => x; return h(n); } public static int F(int n) => Ap(x => x + 1, n);", "return h(n);", TestName = "a variable with two functions")]
  public void AFunctionThatIsAlwaysGiven_IsCalledWithoutATest(string members, string call) => Assert.That(InClass(members), Does.Contain(call).And.Not.Contain(Test));

  /// <summary>Equivalence class: a function of the library that the translation brings along, the stable sort, is given one at every call.</summary>
  [Test]
  public void AComparison_IsCalledWithoutATest()
    => Assert.That(Written(JavaScriptFrontend.Import("sorted.mjs", "export function f(n) { const a = [n | 0, 5, 2, 9]; a.sort((x, y) => x - y); return a[0] * 10 + a[1]; }").Module!), Does.Contain("if (compare(").And.Not.Contain(Test));

  /// <summary>Equivalence classes and boundaries of a value that may be <c>null</c>, or that nobody can know of.</summary>
  [TestCase("static int Ap(Func<int, int> g, int n) => g(n); public static int F(int n) => Ap(x => x + n, 1) + Ap(null, 2);", TestName = "null at one call")]
  [TestCase("static int Ap(Func<int, int> g, int n) => g(n); public static int F(int n) => Ap(n > 2 ? x => x + 1 : null, n);", TestName = "null in one branch")]
  [TestCase("static int In(Func<int, int> g, int n) => g(n); static int Ap(Func<int, int> g, int n) => In(g, n); public static int F(int n) => Ap(null, n);", TestName = "null passed on")]
  [TestCase("static int Ap(Func<int, int> g, int n) { if (n > 1) g = null; return g(n); } public static int F(int n) => Ap(x => x + 1, n);", TestName = "null assigned")]
  [TestCase("static void Out(ref Func<int, int> g) { g = null; } static int Ap(Func<int, int> g, int n) { Out(ref g); return g(n); } public static int F(int n) => Ap(x => x + 1, n);", TestName = "null through a reference")]
  [TestCase("static int Ap(Func<int, int> g, int n) => g(n); public static int F(List<Func<int, int>> l, int n) => Ap(l[0], n);", TestName = "out of a list")]
  [TestCase("public static int F(List<Func<int, int>> l, int n) { int s = 0; foreach (var g in l) s += g(n); return s; }", TestName = "an element of a loop")]
  [TestCase("static IEnumerable<Func<int, int>> Two(int n) { yield return x => x + n; } public static int F(int n) { int s = 0; foreach (var g in Two(n)) s += g(n); return s; }", TestName = "an element of a sequence")]
  [TestCase("static int Ap(Func<Func<int, int>, int> h) => h(null); public static int F(int n) => Ap(g => g(n));", TestName = "a parameter of a closure")]
  [TestCase("public static int F(Func<int, int> g, int n) => g(n);", TestName = "a parameter of a public function")]
  [TestCase("static int Ap(Func<int, int> g, int n) => g(n); static int Of(Func<Func<int, int>, int, int> h, int n) => h(null, n); public static int F(int n) => Ap(x => x, n) + Of(Ap, n);", TestName = "a parameter of a function that is a value")]
  [TestCase("static int Ap(int n, Func<int, int> g = null) => g(n); public static int F(int n) => Ap(n, x => x) + Ap(n);", TestName = "a parameter with a default")]
  public void AnyOtherFunction_IsTested(string members) => Assert.That(InClass(members), Does.Contain(Test));

  /// <summary>Equivalence classes: a field each constructor stores, and the parameters of methods and constructors.</summary>
  [TestCase("public class A { Func<int, int> g; public A(Func<int, int> f) { this.g = f; } public int Run(int n) => this.g(n); } public static class C { public static int F(int n) => new A(x => x + n).Run(n); }", "this->g(n)", TestName = "a field")]
  [TestCase("public class A { int k; Func<int, int> g; public A(Func<int, int> f, int n) { if (n < 0) throw new ArgumentException(\"n\"); this.k = n; this.k = this.k + 1; this.g = f; } public A(int n) { this.g = x => x + n; } public int Run(int n) => this.g(n) + this.k; } public static class C { public static int F(int n) => new A(x => x + n, 1).Run(n) + new A(n).Run(1); }", "this->g(n)", TestName = "a field two constructors store")]
  [TestCase("public class A { int k; public A(int n) { this.k = n; } public int Run(Func<int, int> g) => g(this.k); } public static class C { public static int F(int n) => new A(n).Run(x => x + 1); }", "g(this->k)", TestName = "a parameter of a method")]
  [TestCase("public class A { int k; public A(Func<int, int> g, int n) { this.k = g(n); } public int Get() => this.k; } public static class C { public static int F(int n) => new A(x => x + 1, n).Get(); }", "g(n)", TestName = "a parameter of a constructor")]
  public void AFunctionOfAClassThatIsAlwaysGiven_IsCalledWithoutATest(string types, string call) => Assert.That(Written(types), Does.Contain(call).And.Not.Contain(Test));

  /// <summary>Equivalence classes and boundaries of a field that may be empty, and of the parameters of methods.</summary>
  [TestCase("public class A { public Func<int, int> G; public int Run(int n) => this.G(n); } public static class C { public static int F(int n) { var a = new A(); a.G = x => x; return a.Run(n); } }", TestName = "a field no constructor stores")]
  [TestCase("public class A { Func<int, int> g; public A(Func<int, int> f) { this.g = f; } public A(int n) { } public int Run(int n) => this.g(n); } public static class C { public static int F(int n) => new A(x => x + n).Run(n) + new A(n).Run(1); }", TestName = "a field one of two constructors stores")]
  [TestCase("public class A { Func<int, int> g; public A(Func<int, int> f, int n) { if (n > 1) return; this.g = f; } public int Run(int n) => this.g(n); } public static class C { public static int F(int n) => new A(x => x + n, n).Run(n); }", TestName = "a field stored behind a return")]
  [TestCase("public class A { int k; Func<int, int> g; public A(Func<int, int> f, int n) { this.k = this.Run(n); this.g = f; } public int Run(int n) => this.g(n); } public static class C { public static int F(int n) => new A(x => x + n, n).Run(n); }", TestName = "a field stored behind a call of a method")]
  [TestCase("public class A { Func<int, int> g; public A(Func<int, int> f, int n) { Func<int> h = () => this.g(n); int k = h(); this.g = f; } public int Run(int n) => this.g(n); } public static class C { public static int F(int n) => new A(x => x + n, n).Run(n); }", TestName = "a field stored behind a closure that reads it")]
  [TestCase("public class A { Func<int, int> g; public A(Func<int, int> f) { this.g = f; } public void Drop() { this.g = null; } public int Run(int n) => this.g(n); } public static class C { public static int F(int n) { var a = new A(x => x + n); if (n > 1) a.Drop(); return a.Run(n); } }", TestName = "a field that is given null later")]
  [TestCase("public class A { Func<int, int> g; public A(Func<int, int> f) { this.g = f; } static void Out(ref Func<int, int> g) { g = null; } public int Run(int n) { Out(ref this.g); return this.g(n); } } public static class C { public static int F(int n) => new A(x => x + n).Run(n); }", TestName = "a field a reference names")]
  [TestCase("public class A { public int Run(Func<int, int> g, int n) => g(n); } public static class C { public static int F(int n) => n; }", TestName = "a method nothing calls")]
  [TestCase("public class A { public virtual int Run(Func<int, int> g, int n) => g(n); } public class B : A { public override int Run(Func<int, int> g, int n) => g(n + 1); } public static class C { public static int F(int n) => new B().Run(x => x, n); }", TestName = "a virtual method")]
  [TestCase("public interface I { int Run(Func<int, int> g, int n); } public class A : I { public int Run(Func<int, int> g, int n) => g(n); } public static class C { public static int F(int n) { I i = new A(); return i.Run(null, n) + new A().Run(x => x, n); } }", TestName = "a method of an interface")]
  public void AnyOtherFunctionOfAClass_IsTested(string types) => Assert.That(Written(types), Does.Contain(Test));

  /// <summary>Equivalence classes of a closure that is a value: its body stands one step deeper than its statement (#4998).</summary>
  [TestCase("return Ap(x => x + n, n);", "  return ap([n](std::int32_t x) -> std::int32_t {\n    return ", "\n  }, n);", TestName = "in a function")]
  [TestCase("int s = 0; for (int i = 0; i < 2; i++) s += Ap(x => x * 2, n); return s;", ") -> std::int32_t {\n      return ", "\n    }, n)", TestName = "in a loop")]
  [TestCase("return Ap(x => Ap(y => y + x, x), n);", ") -> std::int32_t {\n      return ", "\n    }, x);\n  }, n);", TestName = "in another closure")]
  [TestCase("return Ap(x => { Func<int> up = () => ++x; return up() + x; }, n);", ") -> std::int32_t {\n    auto ply_cell_x = std::make_shared<std::int32_t>(x);\n    ", "\n  }, n);", TestName = "with a parameter in a cell")]
  public void AClosure_IsIndentedWithItsStatement(string body, string inside, string end)
    => Assert.That(InClass($"static int Ap(Func<int, int> g, int n) => g(n); public static int F(int n) {{ {body} }}"), Does.Contain(inside).And.Contain(end));

  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Setf {
      public class Absorber { readonly Func<int[], int> take; readonly int[] held = new int[3]; int pending; public int Sum; public Absorber(Func<int[], int> take) { this.take = take; } public void Add(int v) { if (this.pending == 3) { this.Sum = this.Sum * 7 + this.take(this.held); this.pending = 0; } this.held[this.pending++] = v; } public int Finish(Func<int[], int, int> last) => last(this.held, this.pending) + this.Sum * 10; }
      public class Early { readonly Func<int, int> g; public int Seen; public Early(Func<int, int> f, int n) { try { this.Seen = this.Run(n); } catch (NullReferenceException) { this.Seen = -5; } this.g = f; } public int Run(int n) => this.g(n); }
      public class Swapped { Func<int, int> g; public Swapped(Func<int, int> f) { this.g = f; } public int Run(int n) { int r = this.g(n); this.g = x => x * 100 + r; return r + this.g(n); } public int Self(int n) { this.g = x => { this.g = y => y - 1; return x + n * 2; }; return this.g(n) * 10 + this.g(n); } }
      static int Scale(int x) => x * 3 + 1;
      static int Inner(Func<int, int> g, int n) => g(g(n));
      static int Outer(Func<int, int> g, int n) => Inner(g, n) + Inner(x => g(x) - 1, n) * 10;
      static int Left(Func<int, int> g, int n) { try { return g(n); } catch (NullReferenceException) { return -1; } }
      static int Count(Func<int, int> g, int n) { int s = 0; for (int i = 0; i < 4; i++) { s = s * 3 + g(i + n); if (s % 2 == 0) g = x => x + s; } return s; }
      static int Next(int[] a) => ++a[0];
      static int Pair(Func<int, int, int> g, int[] a) => g(Next(a), Next(a)) * 10 + a[0];
      public static int Absorbed(int n) { int c = 0; var a = new Absorber(b => { c++; return b[0] * b[1] + b[2]; }); for (int i = 0; i < 8; i++) a.Add(i * n + 1); return a.Finish((b, k) => b[0] + k) * 10 + c; }
      public static int Seen(int n) { var e = new Early(x => x + n, n); return e.Seen * 100 + e.Run(4); }
      public static int Replaced(int n) { var s = new Swapped(x => x + 2); return s.Run(n) * 1000 + s.Self(n); }
      public static int Passed(int n) => Outer(Scale, n) * 7 + Outer(x => x + n, 2);
      public static int Missing(int n) => Left(n > 1 ? null : x => x + 5, n) * 10 + Left(x => x, n);
      public static int Chosen(int n) => Count(n > 2 ? x => x * 2 : x => x + 7, n);
      public static int Ordered(int n) => Pair((x, y) => x * 5 - y, new[] { n });
      public static int Thrown(int n) { int[] a = { 1, 2, 3 }; try { return Inner(k => a[k] * 2, n); } catch (IndexOutOfRangeException) { return -2; } }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 4.</summary>
  private const string Values = """
    Absorbed: 1632 6192 13152 22512 34272
    Seen: -496 -495 -494 -493 -492
    Replaced: 3999 106030 208061 310092 412123
    Passed: 30 745 1460 2175 2890
    Missing: 50 61 -8 -7 -6
    Chosen: 387 560 493 474 623
    Ordered: 32 73 114 155 196
    Thrown: 6 -2 -2 -2 -2
    """;

  /// <summary>The values of .NET, by the interpreter and by C++ under the sanitizers.</summary>
  [Test, Category("Slow")]
  public void SetFunctions_GiveTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "setf", Values, [.. Enumerable.Range(0, 5)], standard);

  /// <summary>The absorber of a hash in JavaScript, which calls one function for each block and one at the end: the values of node.</summary>
  [Test, Category("Slow")]
  public void AnAbsorberOfJavaScript_GivesTheValuesOfNode() {
    var module = JavaScriptFrontend.Import("absorb.mjs", """
      class Absorber {
        /** @param {number} size @param {function(Uint8Array): void} take */
        constructor(size, take) { if (size < 1) throw new Error('size'); this.size = size | 0; this.take = take; this.held = new Uint8Array(size); this.pending = 0; }
        /** @param {Uint8Array} data */
        absorb(data) { for (let i = 0; i < data.length; i++) { if (this.pending === this.size) { this.take(this.held); this.pending = 0; } this.held[this.pending++] = data[i]; } }
        /** @param {function(Uint8Array, number): void} last */
        finish(last) { last(this.held, this.pending); }
      }
      class Sum {
        constructor() { this.state = 7; this.absorber = new Absorber(4, block => { this.mix(block); }); }
        /** @param {Uint8Array} block */
        mix(block) { for (let i = 0; i < 4; i++) this.state = (Math.imul(this.state, 31) + block[i]) >>> 0; }
        /** @param {Uint8Array} data @returns {number} */
        run(data) { this.absorber.absorb(data); this.absorber.finish((block, n) => { block[n & 3] = 128; this.mix(block); }); return this.state; }
      }
      export function sum(n) { n = n | 0; const data = new Uint8Array(n); for (let i = 0; i < n; i++) data[i] = i * 7 + n; return new Sum().run(data) | 0; }
      """).Module!;
    Assert.That(Written(module), Does.Contain("this->take(this->held)").And.Contain("last(").And.Not.Contain(Test));
    var output = CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, """
      #include "absorb.hpp"
      #include <iostream>

      int main() {
        for (int n = 0; n < 11; n += 2)
          std::cout << absorb::sum(n) << '\n';
      }
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd(), Is.EqualTo("""
      10277895
      6536846
      10289049
      1350868407
      -1916532921
      -1528746267
      """.ReplaceLineEndings("\n")));
  }

}
