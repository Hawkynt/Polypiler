using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// Values as text (#1747), case by case: the forms the fixture leaves out, the constants folded at
/// import, and every form the import refuses. Each expected text is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonTextTests {

  private static string Run(string body, params object[] arguments)
    => PythonOutcome.Interpreted(PythonSnippet.Module($"def f(n: int, s: str) -> str:\n  return {body}\n"), new PythonCall("f", arguments), PythonOutcome.ShowPython);

  private static IrModule Module(string body) => PythonSnippet.Module($"def f(n: int, s: str) -> str:\n  return {body}\n");

  [TestCase("str(5)", "str '5'")]
  [TestCase("repr(-12)", "str '-12'")]
  [TestCase("str(True)", "str 'True'")]
  [TestCase("repr(False)", "str 'False'")]
  [TestCase("str(None)", "str 'None'")]
  [TestCase("repr(None)", "str 'None'")]
  [TestCase("f''", "str ''")]
  [TestCase("f'abc'", "str 'abc'")]
  [TestCase("f'{{}}'", "str '{}'")]
  [TestCase("f'{None}'", "str 'None'")]
  [TestCase("f'{None!r}'", "str 'None'")]
  public void AConstant_IsItsTextAtImport(string body, string expected) {
    Assert.That(Run(body, 0L, ""), Is.EqualTo(expected));
    Assert.That(PythonSnippet.Statements(Module(body).Functions.Single().Body).OfType<IrReturn>().Single().Value, Is.InstanceOf<IrStrConst>());
  }

  [TestCase("str(len(s))", "abc", "str '3'")]
  [TestCase("str(n)", "", "str '-7'")]
  [TestCase("repr(n > 0)", "", "str 'False'")]
  [TestCase("f'{s}'", "x", "str 'x'")]
  [TestCase("f'{s!s}{s!r}'", "x", "str \"x'x'\"")]
  [TestCase("repr(s)", "\u0378", "str \"'\\\\u0378'\"")]
  [TestCase("repr(s)", "\U000E0001", "str \"'\\\\U000e0001'\"")]
  [TestCase("repr(s)", "\u00e9", "str \"'\u00e9'\"")]
  [TestCase("repr(s)", "\u00ad", "str \"'\\\\xad'\"")]
  [TestCase("repr(s)", "\U00010000", "str \"'\U00010000'\"")]
  [TestCase("repr(s)", "\x7f\x1f", "str \"'\\\\x7f\\\\x1f'\"")]
  [TestCase("repr(s)", "\U0010FFFF", "str \"'\\\\U0010ffff'\"")]
  [TestCase("repr(s)", "\ue000", "str \"'\\\\ue000'\"")]
  [TestCase("repr(s)", " \u3000", "str \"' \\\\u3000'\"")]
  public void AValue_IsTheTextCPythonGives(string body, string text, string expected)
    => Assert.That(Run(body, -7L, text), Is.EqualTo(expected));

  [TestCase(0L, "str \"'a' a 'a'a\"")]
  [TestCase(1L, "str '1 1 11'")]
  public void AValueOfSeveralTypes_IsTheTextCPythonGives(long n, string expected)
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module("def f(n: int) -> str:\n  x = 1 if n else 'a'\n  return repr(x) + ' ' + str(x) + ' ' + f'{x!r}{x}'\n"),
      new PythonCall("f", [n]), PythonOutcome.ShowPython), Is.EqualTo(expected));

  /// <summary>The table of the code points that are not printable goes with the module only where the <c>repr</c> of a <c>str</c> reads it.</summary>
  [Test]
  public void TheTableOfPrintableCodePoints_IsAConstantOfTheModulesThatReadIt() {
    Assert.That(Module("repr(s)").Constants.Select(constant => constant.Name), Is.EqualTo(new[] { "PlyPyNonPrintable" }));
    Assert.That(Module("str(n)").Constants, Is.Empty);
  }

  [TestCase("f'{n:02d}'", "error PLY1822: string operation 'f-string format spec' is not supported")]
  [TestCase("f'{s!a}'", "error PLY1822: string operation 'f-string conversion !a' is not supported")]
  [TestCase("repr()", "error PLY1822: string operation 'repr()' is not supported")]
  [TestCase("repr(n, n)", "error PLY1822: string operation 'repr(n, n)' is not supported")]
  [TestCase("repr(s=n)", "error PLY1822: string operation 'repr(s=n)' is not supported")]
  [TestCase("ascii(n)", "error PLY1822: string operation 'ascii(n)' is not supported")]
  [TestCase("repr([n])", "error PLY1822: string operation 'repr() of a value of the type list[int]' is not supported")]
  [TestCase("str([n])", "error PLY1822: string operation 'str() of a value of the type list[int]' is not supported")]
  [TestCase("f'{[n]}'", "error PLY1822: string operation 'str() of a value of the type list[int]' is not supported")]
  [TestCase("f'{(n, n)!r}'", "error PLY1822: string operation 'repr() of a value of the type tuple[int, int]' is not supported")]
  [TestCase("t'{n}'", "error PLY1822: string operation 't-string' is not supported")]
  public void AFormOutsideTheScope_IsRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals($"def f(n: int, s: str) -> str:\n  return {body}\n"), Has.Some.Contains(diagnostic));

}
