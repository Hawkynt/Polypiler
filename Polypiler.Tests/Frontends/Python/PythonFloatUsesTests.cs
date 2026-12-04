using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// Parameters proven <c>float</c> by their uses (#1742): only read as an operand of an arithmetic
/// operator whose partner is a float whatever the arguments are, they compute what CPython computes for
/// an <c>int</c> or a <c>float</c> argument alike. Anything else proves nothing and stays <c>PLY1801</c>.
/// </summary>
[TestFixture]
public sealed class PythonFloatUsesTests {

  // CPython 3.14's colorsys.rgb_to_yiq, unchanged.
  private const string _rgbToYiq = "def rgb_to_yiq(r, g, b):\n    y = 0.30*r + 0.59*g + 0.11*b\n    i = 0.74*(r-y) - 0.27*(b-y)\n    q = 0.48*(r-y) + 0.41*(b-y)\n    return (y, i, q)\n";

  private static IrType[] ParameterTypes(IrModule module, string function)
    => [.. module.Functions.Single(candidate => candidate.Name == function).Parameters.Select(parameter => parameter.Type)];

  /// <summary>colorsys's rgb_to_yiq translates as with every parameter hinted <c>float</c>, and gives what CPython gives.</summary>
  [Test]
  public void RgbToYiq_IsTypedAsIfHinted() {
    var module = PythonSnippet.Module(_rgbToYiq);
    var hinted = PythonSnippet.Module(_rgbToYiq.Replace("(r, g, b)", "(r: float, g: float, b: float)"));
    Assert.That(ParameterTypes(module, "rgb_to_yiq"), Is.EqualTo(new[] { IrType.F64, IrType.F64, IrType.F64 }));
    // CPython 3.14: rgb_to_yiq(1, 0, 0) and rgb_to_yiq(1.0, 0.0, 0.0) are both (0.3, 0.599, 0.21299999999999997).
    object[] arguments = [1.0, 0.0, 0.0];
    Assert.That(IrInterpreter.Call(module, "rgb_to_yiq", arguments), Is.EqualTo(new object[] { 0.3, 0.599, 0.21299999999999997 }));
    Assert.That(IrInterpreter.Call(hinted, "rgb_to_yiq", arguments), Is.EqualTo(IrInterpreter.Call(module, "rgb_to_yiq", arguments)));
  }

  [TestCase("return x * 1.0")]
  [TestCase("return 2.5 - x")]
  [TestCase("return -x * 0.5")]
  [TestCase("return x / 2.0")]
  [TestCase("return x // 0.5")]
  [TestCase("return x % 1.5")]
  [TestCase("return x ** 2.0")]
  [TestCase("return x + float(3)")]
  [TestCase("y = 0.5 * x\n    return x - y")]
  [TestCase("y: float = 0.5\n    return x + y")]
  [TestCase("return x + (+1.5)")]
  public void AnOperandAgainstAFloat_IsAFloat(string body)
    => Assert.That(ParameterTypes(PythonSnippet.Module($"def f(x):\n    {body}\n"), "f"), Is.EqualTo(new[] { IrType.F64 }));

  /// <summary>A parameter hinted <c>float</c> is a float partner.</summary>
  [Test]
  public void AHintedFloatParameter_IsAPartner()
    => Assert.That(ParameterTypes(PythonSnippet.Module("def f(x, h: float):\n    return x * h\n"), "f"), Is.EqualTo(new[] { IrType.F64, IrType.F64 }));

  /// <summary>An int beyond 2**53 converts as the operation converts it: CPython's (2**53 + 1) * 1.0 is 9007199254740992.0.</summary>
  [Test]
  public void AnIntBeyondTwoToThe53_ConvertsAsTheOperationDoes()
    => Assert.That(PythonSnippet.Run("def f(x):\n    return x * 1.0\n", "f", (double)(9007199254740992L + 1)), Is.EqualTo("float 9007199254740992.0"));

  [TestCase("return x < 0.5", TestName = "AComparison_ProvesNothing")]
  [TestCase("return x / 2", TestName = "AnIntPartner_ProvesNothing")]
  [TestCase("return max(x, 1.0)", TestName = "APassedOnValue_ProvesNothing")]
  [TestCase("return x", TestName = "AReturnedValue_ProvesNothing")]
  [TestCase("return x << 1.0", TestName = "AShift_ProvesNothing")]
  [TestCase("y = 1\n    return x * y", TestName = "AnIntLocal_ProvesNothing")]
  [TestCase("y = 0.0\n    for y in [1.0]:\n        pass\n    return x * y", TestName = "ALoopVariable_ProvesNothing")]
  [TestCase("y = 0.5\n    y += 1\n    return x * y", TestName = "AnAugmentedLocal_ProvesNothing")]
  [TestCase("return x * (not 1.0)", TestName = "ANegatedPartner_ProvesNothing")]
  [TestCase("return x * (1 < 2.0)", TestName = "AComparisonPartner_ProvesNothing")]
  [TestCase("return not x * 1.0", TestName = "ANotAroundAnOperand_StillProves")]
  public void AnyOtherUse_ProvesNothing(string body) {
    var refusals = PythonSnippet.Import($"def f(x):\n    {body}\n").Diagnostics.Select(diagnostic => diagnostic.ToString()).ToArray();
    if (TestContext.CurrentContext.Test.Name == "ANotAroundAnOperand_StillProves")
      Assert.That(refusals, Has.None.Contains("the type of 'x'"));
    else
      Assert.That(refusals, Has.Some.Contains("error PLY1801: the type of 'x' in 'f' is not known"));
  }

  /// <summary>A function of the module called <c>float</c> is not the built-in.</summary>
  [Test]
  public void AFunctionCalledFloat_IsNotTheBuiltIn()
    => Assert.That(PythonSnippet.Refusals("def float(v: int) -> int:\n    return v\n\ndef f(x):\n    return x * float(2)\n"),
      Has.Some.Contains("error PLY1801: the type of 'x' in 'f' is not known"));

  /// <summary>Another unproven parameter is no partner: two ints multiply exactly.</summary>
  [Test]
  public void AnotherParameter_IsNoPartner() {
    var refusals = PythonSnippet.Refusals("def f(a, b):\n    return a * b + 0.5\n");
    Assert.That(refusals, Has.Some.Contains("the type of 'a' in 'f' is not known"));
    Assert.That(refusals, Has.Some.Contains("the type of 'b' in 'f' is not known"));
  }

  /// <summary>A call in the import types the parameter first; the uses only type what nothing else does.</summary>
  [Test]
  public void ACall_TypesTheParameterFirst() {
    var module = PythonSnippet.Module("def f(x):\n    return x * 1.5\n\ndef g(n: int) -> float:\n    return f(n)\n");
    Assert.That(ParameterTypes(module, "f"), Is.EqualTo(new[] { IrType.BigInt }));
  }

  /// <summary>A parameter with a default takes the default's type, not the uses'.</summary>
  [Test]
  public void ADefault_TypesTheParameter()
    => Assert.That(ParameterTypes(PythonSnippet.Module("def f(x=2):\n    return x * 1.5\n"), "f"), Is.EqualTo(new[] { IrType.BigInt }));

}
