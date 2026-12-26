using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A returned choice of containers is an <c>if</c> with two returns (#3532), so that a returned variable is moved.</summary>
[TestFixture]
public sealed class CppReturnedChoiceTests {

  private const string Buffer = "public static int[] F(int n) { var r = new int[3]; r[0] = n; ";

  private static string Emitted(string members)
    => CppEmitter.Emit(Legalize(ImportCSharp("public static class C { " + members + " }"), CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase(Buffer + "return n > 2 ? r : new int[] { n }; }", 2, TestName = "the first value is a variable")]
  [TestCase(Buffer + "return n > 2 ? new int[] { n } : r; }", 2, TestName = "the second value is a variable")]
  [TestCase(Buffer + "var s = new int[] { 4 }; s[0] = n; return n > 2 ? s : r; }", 2, TestName = "both values are variables")]
  [TestCase(Buffer + "return n > 2 ? n > 5 ? r : new int[] { 1 } : new int[] { n }; }", 3, TestName = "a choice in a choice")]
  [TestCase(Buffer + "while (n > 0) { if (n == 7) return n > 2 ? r : new int[] { n }; --n; } { return r; } }", 3, TestName = "in a loop")]
  public void AReturnedChoiceWithAVariable_IsTwoReturns(string function, int returns) {
    var source = Emitted(function);
    Assert.That(source, Does.Contain("std::vector<std::int32_t> f(").And.Not.Contain("shared_ptr"));
    Assert.That(source.Split("return ").Length - 1 - (source.Split("return arr[").Length - 1), Is.GreaterThanOrEqualTo(returns));
    Assert.That(source, Does.Not.Contain(" ? "));
  }

  [TestCase("public static int F(int n) { var r = n * 3; return n > 2 ? r : n; }", TestName = "a number")]
  [TestCase("public static int[] F(int n) { return n > 2 ? new int[] { 1 } : new int[] { n }; }", TestName = "no variable")]
  public void AnyOtherChoice_Stays(string function) => Assert.That(Emitted(function), Does.Contain(" ? "));

  [Test, Category("Slow")]
  public void TheValues_AreThoseOfTheInterpreter() {
    var module = ImportCSharp("public static class C { static int[] G(int n) { var r = new int[] { 5, 6, 7 }; r[0] = n; return n > 1 ? n > 2 ? r : new int[] { r[n - 1], 1 } : new int[] { r[n + 2] }; } public static int F(int n) { var g = G(n); return g[0] * 10 + g.Length; } }");
    var expected = string.Join(' ', new[] { 0, 2, 3 }.Select(n => Eval(module, "F", n)));
    Assert.That(CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, "#include \"c.hpp\"\n#include <iostream>\nint main() { std::cout << c::f(0) << ' ' << c::f(2) << ' ' << c::f(3); try { c::f(1); } catch (const std::exception& e) { std::cout << e.what(); } }\n"),
      Is.EqualTo(expected + "index out of range"));
  }

}
