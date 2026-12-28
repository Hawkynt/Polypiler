using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Calls of functions whose name a nearer declaration hides (#3264): a parameter, a local variable or a
/// member of the class. Such a call is qualified with the namespace, from the global one on; every other
/// call keeps the bare name. The expected values are written by hand from the rules of C#.
/// </summary>
[TestFixture]
public sealed class CppHiddenFunctionTests {

  private const string Source = """
    using System;

    public class Shape {
      public int width;
      public static int Factor = Runner.Scale(3);

      public Shape(int width) {
        this.width = Runner.Size() + width;
      }

      public int Size() => Runner.Size() + 2;

      public int Scale() => Factor;

      public int Doubled() => Runner.Twice(this.width);
    }

    public class Wide : Shape {
      public Wide(int width) : base(width) {
      }

      public int Both() => Runner.Size() * 100 + this.Size();
    }

    public static class Runner {
      public static int Size() => 40;

      public static int Scale(int x) => x * 10;

      public static int Twice(int x) => x * 3 - x;

      public static int Members() => new Shape(1).Size() * 10000 + new Wide(1).Both();

      public static int Static() => new Shape(1).Scale();

      public static int Constructed() => new Shape(1).Doubled();

      public static int Parameter(int twice) => Twice(twice) + twice;

      public static int Local(int x) {
        var twice = Twice(x);
        return twice + Twice(twice);
      }

      public static int Around(int twice) {
        Func<int, int> f = x => Twice(x) + twice;
        return f(5);
      }

      public static int Inside(int x) {
        Func<int, int> f = twice => Twice(twice) + 1;
        return f(x);
      }

      public static int Captured(int twice) {
        Func<int> next = () => ++twice;
        var first = next();
        return first * 100 + Twice(next());
      }

      public static int Reference(int x) {
        Func<int, int> twice = Twice;
        return twice(x);
      }

      public static int Suffixed(int twice_2) => Twice(twice_2);
    }
    """;

  private const string Driver = """
    #include "runner.hpp"
    #include <iostream>

    int main() {
      std::cout << runner::members() << ' ' << runner::static_() << ' ' << runner::constructed() << ' ' << runner::parameter(7) << ' '
        << runner::local(7) << ' ' << runner::around(7) << ' ' << runner::inside(7) << ' ' << runner::captured(7) << ' '
        << runner::reference(7) << ' ' << runner::suffixed(7);
    }
    """;

  private static string Code(IrModule module, CppEmitOptions? options = null)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, options).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>The definition of a function or a member, up to the brace that closes it.</summary>
  private static string Definition(string code, string name)
    => Regex.Match(code, $@"^(?:\S.* )?{Regex.Escape(name)}\([^;\n]*\{{\n[\s\S]*?^\}}$", RegexOptions.Multiline).Value;

  [TestCase("Shape::Shape", "::runner::size()")]
  [TestCase("Shape::size", "::runner::size()")]
  [TestCase("Wide::both", "::runner::size()")]
  [TestCase("parameter", "::runner::twice(twice)")]
  [TestCase("local", "twice = ::runner::twice(x)")]
  [TestCase("around", "::runner::twice(x)")]
  [TestCase("inside", "::runner::twice(twice)")]
  [TestCase("captured", "::runner::twice(")]
  [TestCase("reference", "::runner::twice(ply_p0)")]
  public void ACallOfAHiddenFunction_IsQualified(string definition, string call)
    => Assert.That(Definition(Code(ImportCSharp(Source)), definition), Does.Contain(call));

  [Test]
  public void TheInitializerOfAStaticField_IsInTheScopeOfItsClass()
    => Assert.That(Code(ImportCSharp(Source)), Does.Contain(" = ::runner::scale(3);"));

  [TestCase("Shape::doubled")]
  [TestCase("suffixed")]
  public void ACallNothingHides_StaysBare(string definition)
    => Assert.That(Definition(Code(ImportCSharp(Source)), definition), Does.Match(@"[^:]twice\(").And.Not.Contain("::runner::"));

  [Test, Category("Slow")]
  public void TheProgram_CompilesAndGivesWhatTheSourceDoes() {
    var module = ImportCSharp(Source);
    const string expected = "424042 30 82 21 42 17 15 818 14 14";
    var functions = new (string Name, object[] Arguments)[] {
      ("Members", []), ("Static", []), ("Constructed", []), ("Parameter", [7]), ("Local", [7]),
      ("Around", [7]), ("Inside", [7]), ("Captured", [7]), ("Reference", [7]), ("Suffixed", [7])
    };
    Assert.That(string.Join(' ', functions.Select(function => Eval(module, function.Name, function.Arguments))), Is.EqualTo(expected));
    CompileAndRunAllStandards(module, Driver, output => Assert.That(output.Trim(), Is.EqualTo(expected)));
  }

  [Test, Category("Slow")]
  public void ANamespaceThatRepeatsASegment_IsNamedFromTheGlobalOne() {
    var module = ImportCSharp(Source);
    var options = CppEmitOptions.Default with { Namespace = "alpha.alpha" };
    Assert.That(Definition(Code(module, options), "Shape::size"), Does.Contain("::alpha::alpha::size()"));
    CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, Driver.Replace("runner::", "alpha::alpha::", StringComparison.Ordinal), options);
  }

  [Test, Category("Slow")]
  public void AForeignFunctionAParameterHides_IsQualified() {
    var given = L("ply_test_triple", IrType.I32);
    var plain = L("x", IrType.I32);
    var foreign = new IrForeignFunction("ply_test_triple", false, "native", IrType.I32, [new("x", IrType.I32, IrMarshal.Blittable)]);
    var module = new IrModule("Runner", [
      Function("Hidden", IrType.I32, [given], new IrReturn(new IrForeignCall(foreign.Name, IrType.I32, [R(given)]))),
      Function("Plain", IrType.I32, [plain], new IrReturn(new IrForeignCall(foreign.Name, IrType.I32, [R(plain)])))
    ]) { ForeignFunctions = [foreign] };
    var code = Code(module);
    Assert.Multiple(() => {
      Assert.That(Definition(code, "hidden"), Does.Contain("::runner::ply_test_triple(ply_test_triple)"));
      Assert.That(Definition(code, "plain"), Does.Not.Contain("::runner::"));
    });
    var output = CompileAndRun(module, CppProfile.Cpp20, "#include \"runner.hpp\"\n#include <iostream>\n\nint main() {\n  std::cout << runner::hidden(14) + runner::plain(1);\n}\n",
      companionCpp: "#include <cstdint>\nextern \"C\" std::int32_t ply_test_triple(std::int32_t x) { return 3 * x; }\n");
    Assert.That(output, Is.EqualTo("45"));
  }

}
