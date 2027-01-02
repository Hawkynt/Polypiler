using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A condition that chooses between two functions: each closure of C++ has a type of its own (#4972).</summary>
[TestFixture]
public sealed class CppChosenFunctionTests {

  private const string Program = """
    using System;
    public static class Pick {
      public class Scale { public int By; public int Times(int x) => x * this.By; }
      static int Twice(int x) => x * 2;
      static int Thrice(int x) => x * 3;
      static Func<int, int> Maybe(int n) => n < 2 ? null : x => x + n;
      public static int Lambdas(int n) { Func<int, int> g = n > 1 ? x => x + n : x => x - n; return g(10); }
      public static int Returned(int n) { Func<int, Func<int, int>> m = k => k <= 0 ? (x => x + n) : (x => x * k); return m(n)(10); }
      public static int Named(int n) { Func<int, int> g = n > 1 ? Twice : Thrice; return g(10); }
      public static int Mixed(int n) { Func<int, int> h = x => x + 5; Func<int, int> g = n > 1 ? h : Twice; Func<int, int> k = n > 2 ? x => x + n : h; return g(10) * 100 + k(1); }
      public static int Methods(int n) { var s = new Scale { By = n }; Func<int, int> g = n > 1 ? s.Times : x => x; return g(10); }
      public static int Nested(int n) { Func<int, int> g = n > 2 ? x => x + 1 : n > 1 ? x => x + 2 : x => x + 3; return g(10); }
      public static int Missing(int n) { var g = Maybe(n); return g == null ? -1 : g(10); }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 4.</summary>
  private const string Values = """
    Lambdas: 10 9 12 13 14
    Returned: 10 10 20 30 40
    Named: 30 30 20 20 20
    Mixed: 2006 2006 1506 1504 1505
    Methods: 10 10 20 30 40
    Nested: 13 13 12 11 11
    Missing: -1 -1 12 13 14
    """;

  [TestCase("x => x + n", "x => x - n", "? std::function<std::int32_t(std::int32_t)>([", TestName = "two lambdas")]
  [TestCase("null", "x => x - n", "? std::function<std::int32_t(std::int32_t)>(nullptr) : [", TestName = "no function and a lambda")]
  [TestCase("h", "x => x - n", "? h : [", TestName = "a variable and a lambda")]
  public void TheFirstFunction_NamesTheType(string first, string second, string expected) {
    var module = ImportCSharp($"using System; public static class C {{ public static int F(int n, Func<int, int> h) {{ Func<int, int> g = n > 1 ? {first} : {second}; return g(n); }} }}");
    Assert.That(CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(expected));
  }

  /// <summary>The values of .NET, by the interpreter and by C++ under the sanitizers.</summary>
  [Test, Category("Slow")]
  public void AChosenFunction_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "pick", Values, [.. Enumerable.Range(0, 5)], standard);

}
