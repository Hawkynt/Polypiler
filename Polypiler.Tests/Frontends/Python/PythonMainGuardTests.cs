using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// The calls under <c>if __name__ == "__main__":</c> (#1738): the block is not translated, but what it
/// passes the functions of the import types their parameters as a call anywhere else in the import does.
/// </summary>
[TestFixture]
public sealed class PythonMainGuardTests {

  private const string _adler32 = "def adler32(data):\n  a, b = 1, 0\n  for byte in data:\n    a = (a + byte) % 65521\n    b = (b + a) % 65521\n  return (b << 16) | a\n\n";

  private static IrType ParameterType(IrModule module, string function, int index = 0)
    => module.Functions.Single(candidate => candidate.Name == function).Parameters[index].Type;

  /// <summary>The guard's only call types the parameter, as a hint would.</summary>
  [Test]
  public void TheGuardsOnlyCall_TypesTheParameter() {
    var module = PythonSnippet.Module(_adler32 + "if __name__ == '__main__':\n  print(adler32(b'abc'))\n");
    var hinted = PythonSnippet.Module(_adler32.Replace("adler32(data)", "adler32(data: bytes)"));
    Assert.That(ParameterType(module, "adler32"), Is.EqualTo(ParameterType(hinted, "adler32")));
    Assert.That(module.Functions.Single(function => function.Name == "adler32").ReturnType, Is.EqualTo(IrType.BigInt));
    // CPython: adler32(b"abc") is 38600999, 0x024d0127.
    Assert.That(PythonOutcome.Interpreted(module, new PythonCall("adler32", [new byte[] { 97, 98, 99 }])), Is.EqualTo("int 38600999"));
  }

  /// <summary>The guard is still not translated: nothing it does becomes a function or a statement of the module.</summary>
  [Test]
  public void TheGuard_IsNotTranslated() {
    var module = PythonSnippet.Module("def f(x):\n  return x + 1\n\nif __name__ == '__main__':\n  print(f(2))\n");
    Assert.That(module.Functions.Select(function => function.Name), Is.EqualTo(new[] { "f" }));
    Assert.That(PythonSnippet.Statements(module.Functions.Single().Body).OfType<IrWriteLine>(), Is.Empty);
    Assert.That(PythonSnippet.Run("def f(x):\n  return x + 1\n\nif __name__ == '__main__':\n  print(f(2))\n", "f", 41L), Is.EqualTo("int 42"));
  }

  /// <summary>A name the guard assigns is no module variable: an argument that reads it passes no type, and the parameter is a variant (#1985).</summary>
  [Test]
  public void AGuardName_GivesNoType() {
    const string source = "def f(x):\n  return x\n\nif __name__ == '__main__':\n  v = 3\n  f(v)\n";
    Assert.That(PythonSnippet.Module(source).Functions.Single(function => function.Name == "f").Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.Variant }));
  }

  [TestCase("f(x=2.5)", "float 3.5", 2.5)]
  [TestCase("f(2)", "int 3", 2L)]
  [TestCase("for i in range(3):\n    f(2)", "int 3", 2L)]
  [TestCase("if True:\n    f(2)\n  else:\n    pass", "int 3", 2L)]
  [TestCase("try:\n    f(2)\n  except ValueError:\n    pass", "int 3", 2L)]
  [TestCase("while False:\n    f(2)", "int 3", 2L)]
  [TestCase("with open('x') as handle:\n    f(2)", "int 3", 2L)]
  public void EveryCallInTheGuard_TypesTheParameter(string guard, string expected, object argument)
    => Assert.That(PythonSnippet.Run($"def f(x):\n  return x + 1\n\nif __name__ == '__main__':\n  {guard}\n", "f", argument), Is.EqualTo(expected));

  /// <summary>A constructor called in the guard types the parameters of its <c>__init__</c>.</summary>
  [Test]
  public void AConstructorCalledInTheGuard_TypesItsParameters() {
    const string source = "class Point:\n  def __init__(self, x, y):\n    self.x = x\n    self.y = y\n\ndef total(p: Point) -> int:\n  return p.x + p.y\n\n"
      + "if __name__ == '__main__':\n  print(total(Point(1, 2)))\n";
    Assert.That(PythonSnippet.Import(source).Diagnostics, Is.Empty);
  }

  /// <summary>Two guard calls of two kinds join as two calls elsewhere do: an int and a str make a variant.</summary>
  [Test]
  public void GuardCallsOfTwoKinds_MakeAVariant() {
    var module = PythonSnippet.Module("def f(x):\n  return x\n\nif __name__ == '__main__':\n  f(1)\n  f('a')\n");
    Assert.That(ParameterType(module, "f").IsVariant, Is.True);
  }

  /// <summary>A hint is kept: an int passed to a float parameter is converted, never the other way round.</summary>
  [Test]
  public void AHintedParameter_KeepsItsHint() {
    var module = PythonSnippet.Module("def f(x: float) -> float:\n  return x\n\nif __name__ == '__main__':\n  f(1)\n");
    Assert.That(ParameterType(module, "f"), Is.EqualTo(IrType.F64));
  }

  /// <summary>A call of something that is no function of the import passes nothing.</summary>
  [Test]
  public void ACallOfABuiltIn_PassesNothing() {
    const string source = "def f(x):\n  return x\n\nif __name__ == '__main__':\n  print(len('abc'))\n";
    Assert.That(PythonSnippet.Module(source).Functions.Single(function => function.Name == "f").Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.Variant }));
  }

}
