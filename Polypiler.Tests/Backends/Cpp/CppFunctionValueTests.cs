using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A call of a function value is a call of the function where it stands (#3580): the function, the arguments from left
/// to right and the test for <c>null</c> keep their order, and a function that may go away while it runs is copied.
/// </summary>
[TestFixture]
public sealed class CppFunctionValueTests {

  private static readonly IrType _unary = IrType.Function(IrType.I32, IrType.I32);

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static readonly IrLocal _x = L("x", IrType.I32);

  private const string Program = """
    using System;
    public class Holder { public Func<int, int>? F; public int Count; public int[] Data; public Holder(int[] data) { this.Data = data; } public int Add(int x) { return x + this.Count; } }
    public static class C {
      static int _c;
      static int Next() { _c = _c + 1; return _c; }
      static int Tick(Holder h) { h.Count = h.Count + 1; return h.Count; }
      static Func<int, int> Make(int n) { return x => x * 3 + n; }
      static int Apply(Func<int, int, int> f, int a) { return f(a, a + 1); }
      static int Three(Func<int, int, int, int> f, int n) { _c = n; int t = n; return f(Next(), Next(), Next()) * 10 + f(t, t = 3, t); }
      public static int Direct(int n) { int s = 0; for (int i = 0; i < 3; ++i) s = s * 7 + Make(i)(n) + Apply((a, b) => a * b - n, i); return s; }
      public static int Order(int n) { return Three((a, b, c) => a * 100 + b * 10 + c, n); }
      public static int Missing(int n) { var h = new Holder(new int[1]); if (n > 0) h.F = x => x + 1; int r = 0; try { r = h.F!(Tick(h)); } catch (NullReferenceException) { r = 50; } try { r += h.F!(1); } catch (NullReferenceException) { r += 7; } return r * 10 + h.Count; }
      public static int Replaced(int n) { var h = new Holder(new int[1]); h.F = x => { h.F = y => y * 100; return x + n; }; return h.F(1) * 1000 + h.F(2); }
      public static int Given(int n) { Func<int, int> f = x => x + 1; Func<int, int> g = x => x * 10; if (n > 2) g = Make(n); return f((f = g)(n)) * 100 + f(2); }
      public static int Written(int n) { Action<int[], int> put = (a, i) => { a[i] = a[i] + n; }; var h = new Holder(new int[] { 1, 2 }); put(h.Data, 1); put(h.Data, 0); return h.Data[0] * 100 + h.Data[1]; }
      public static int Bound(int n) { var h = new Holder(new int[1]); h.Count = n; Func<int, int> f = x => h.Add(x); h.Count = n + 1; return f(Tick(h)) * 10 + f(4); }
      public static int Looped(int n) { Func<int, bool> less = x => x < n; int i = 0; while (less(i) && i < 9) ++i; return i > 2 && less(i - 1) ? i : -i; }
    }
    """;

  private static string Emitted(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase("ply_nonnull_fn(make(i))(*ply_cell_n)", TestName = "a function a call gives")]
  [TestCase("held_1 = h->f;\n    std::int32_t held_2 = tick(h);\n    r = ply_nonnull_fn(held_1)(held_2);", TestName = "an argument with an effect runs before the test")]
  [TestCase("ply_nonnull_fn(std::function<std::int32_t(std::int32_t)>((*h)->f))(1)", TestName = "a function that replaces its place is copied")]
  [TestCase("held_2 = ply_nonnull_fn(f = g)(n);", TestName = "an argument that replaces the function")]
  public void ACallOfAFunctionValue_IsACall(string expected) => Assert.That(Emitted(ImportCSharp(Program)), Does.Contain(expected).And.Not.Contain("[&]"));

  /// <summary>Two arguments that do not commute are held; two that only read are not.</summary>
  [Test]
  public void Arguments_AreHeldOnlyWhereTheirOrderCounts() {
    var (f, step) = (L("f", IrType.Function(IrType.I32, IrType.I32, IrType.I32)), new IrBind(_x, I(3)));
    string Of(IrExpr first, IrExpr second) => Emitted(new IrModule("M", [Function("g", IrType.I32, [f, _n, _x], new IrReturn(new IrInvoke(IrType.I32, R(f), [first, second])))]));
    Assert.Multiple(() => {
      Assert.That(Of(R(_n), R(_x)), Does.Contain("return ply_nonnull_fn(f)(n, x);"));
      Assert.That(Of(R(_x), step), Does.Contain("held_1 = x;").And.Contain("held_2 = x = 3;").And.Contain("ply_nonnull_fn(f)(held_1, held_2)"));
    });
  }

  /// <summary>The array of an object a call gives: the call runs, then the missing function is found.</summary>
  [Test, Category("Slow")]
  public void ACallInsideAnArgument_RunsBeforeTheTest() {
    var module = ImportCSharp("""
      using System;
      public class Holder { public Func<int[], int>? F; public int Count; public int[] Data; public Holder(int[] data) { this.Data = data; } }
      public static class C {
        static Holder Counted(Holder h) { h.Count = h.Count + 1; return h; }
        public static int Run() { var h = new Holder(new int[1]); try { return h.F!(Counted(h).Data); } catch (NullReferenceException) { return h.Count; } }
      }
      """);
    Assert.That(Eval(module, "Run"), Is.EqualTo(1));
    CompileAndRunAllStandards(module, "#include \"c.hpp\"\n#include <iostream>\nint main() { std::cout << c::run(); }\n", output => Assert.That(output, Is.EqualTo("1")));
  }

  /// <summary>A constant text and <c>null</c> become what the parameter of the function is.</summary>
  [Test, Category("Slow")]
  public void ATextAndNull_AreGivenAsTheParameterTakesThem() {
    var module = JavaScriptFrontend.Import("m.js", """
      class A { constructor(k) { /** @type {function(string|null, string): number} */ this.g = (s, t) => (s === null ? k : s.length) * 10 + t.length; } }
      export function f(n) { n = n | 0; const a = new A(n); return a.g('abc', 'de') * 100 + a.g(null, ''); }
      """).Module!;
    Assert.That(Emitted(module), Does.Contain("(\"abc\", \"de\")"));
    CompileAndRunAllStandards(module, "#include \"m.hpp\"\n#include <iostream>\nint main() { std::cout << m::f(7); }\n", output => Assert.That(output, Is.EqualTo("3270")));
  }

  /// <summary>A lambda that captures something has no test for <c>null</c> a compiler would take.</summary>
  [Test, Category("Slow")]
  public void AFunctionMadeWhereItIsCalled_IsCalledWithoutATest() {
    var twice = Function("twice", false, IrType.I32, [_x], new IrReturn(Bin(IrBinaryOp.Add, R(_x), R(_x))));
    var lambda = new IrLambda(_unary, [_n], [_x], [], new IrBlock([new IrReturn(Bin(IrBinaryOp.Add, R(_x), R(_n)))]));
    var module = new IrModule("M", [
      twice,
      Function("made", IrType.I32, [_n], new IrReturn(new IrInvoke(IrType.I32, lambda, [I(4)]))),
      Function("named", IrType.I32, [_n], new IrReturn(new IrInvoke(IrType.I32, new IrFunctionRef(_unary, "twice"), [R(_n)])))
    ]);
    Assert.That(Emitted(module), Does.Not.Contain("ply_nonnull_fn"));
    Assert.That((Eval(module, "made", 3), Eval(module, "named", 3)), Is.EqualTo((7, 6)));
    CompileAndRunAllStandards(module, "#include \"m.hpp\"\n#include <iostream>\nint main() { std::cout << m::made(3) << ' ' << m::named(3); }\n", output => Assert.That(output, Is.EqualTo("7 6")));
  }

  /// <summary>What .NET 10 writes for the program, for 0, 1, 2, 3 and 5.</summary>
  private const string Expected = "29 1263 571 1200 120 102 46 0 143 2473 41 2200 1120 203 67 -1 257 3683 41 3200 2120 304 88 -2 371 4893 41 4200 1309 405 109 3 599 7313 41 6200 2111 607 151 5";

  private static readonly int[] _numbers = [0, 1, 2, 3, 5];

  private static readonly string[] _functions = ["Direct", "Order", "Missing", "Replaced", "Given", "Written", "Bound", "Looped"];

  [Test]
  public void TheInterpreter_GivesWhatDotNetGives() {
    var module = ImportCSharp(Program);
    Assert.That(string.Join(' ', _numbers.SelectMany(n => _functions.Select(name => Convert.ToString(Eval(module, name, n), CultureInfo.InvariantCulture)))), Is.EqualTo(Expected));
  }

  /// <summary>Each profile, with every warning an error and freed or wrong memory an end of the run.</summary>
  [Test, Category("Slow"), Platform(Exclude = "Win", Reason = "MinGW has no AddressSanitizer")]
  public void TheProgram_GivesWhatDotNetGives([Values(0, 1, 2)] int standard) {
    var profile = AllProfiles[standard];
    var calls = string.Concat(_numbers.SelectMany(n => _functions.Select(name => $"  std::cout << c::{name.ToLowerInvariant()}({n}) << ' ';\n")));
    var output = CompileAndRun(Legalize(ImportCSharp(Program), profile), profile, $"#include \"c.hpp\"\n#include <iostream>\nint main() {{\n{calls}}}\n", flags: ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"]);
    Assert.That(output.TrimEnd(), Is.EqualTo(Expected));
  }

}
