using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// The format-spec mini-language (#1750), case by case: the boundaries and the errors of each type's
/// spec, a value of several types, <c>str.format</c> on a constant template and the forms the import
/// refuses. Each expected text and message is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonFormatTests {

  private const string Source = """
    def fi(n: int, k: int, spec: str) -> str:
        return format(n * 2 ** k, spec)


    def ff(x: float, spec: str) -> str:
        return format(x, spec)


    def fs(s: str, spec: str) -> str:
        return format(s, spec)


    def fb(b: bool, spec: str) -> str:
        return format(b, spec)


    def fv(n: int, spec: str) -> str:
        x = None
        if n == 0:
            x = 1
        elif n == 1:
            x = "a"
        elif n == 2:
            x = 2.5
        elif n == 3:
            x = True
        return format(x, spec)

    """;

  private static IrModule? _module;

  private static IrModule Module => _module ??= PythonSnippet.Module(Source);

  /// <summary>What the interpreter gives for a call: the text, or the exception CPython's name and its message.</summary>
  private static string Run(IrModule module, string function, params object[] arguments) {
    var parameters = module.Functions.First(candidate => candidate.Name == function).Parameters;
    try {
      return PythonOutcome.ShowPython(IrInterpreter.Call(module, function,
        [.. arguments.Select((argument, index) => parameters[index].Type.IsBigInt && argument is long integer ? (BigInteger)integer : argument)]));
    } catch (IrException exception) {
      return $"raise {PythonOutcome.Exception(exception.Class.Name)}: {exception.Message}";
    }
  }

  private static string Body(string body, long n = -7, string s = "ab")
    => Run(PythonSnippet.Module($"def f(n: int, s: str) -> str:\n  return {body}\n"), "f", n, s);

  /// <summary><c>format(n * 2 ** k, spec)</c>.</summary>
  [TestCase(0L, 0L, "c", "str '\\x00'")]
  [TestCase(-1L, 0L, "c", "raise OverflowError: %c arg not in range(0x110000)")]
  [TestCase(1L, 63L, "c", "raise OverflowError: Python int too large to convert to C long")]
  [TestCase(-1L, 63L, "c", "raise OverflowError: %c arg not in range(0x110000)")]
  [TestCase(1114112L, 0L, "c", "raise OverflowError: %c arg not in range(0x110000)")]
  [TestCase(65L, 0L, "+c", "raise ValueError: Sign not allowed with integer format specifier 'c'")]
  [TestCase(65L, 0L, "#c", "raise ValueError: Alternate form (#) not allowed with integer format specifier 'c'")]
  [TestCase(65L, 0L, "^3c", "str ' A '")]
  [TestCase(5L, 0L, ".2d", "raise ValueError: Precision not allowed in integer format specifier")]
  [TestCase(5L, 0L, "zd", "raise ValueError: Negative zero coercion (z) not allowed in integer format specifier")]
  [TestCase(5L, 0L, ",x", "raise ValueError: Cannot specify ',' with 'x'.")]
  [TestCase(5L, 0L, "_,d", "raise ValueError: Cannot specify both ',' and '_'.")]
  [TestCase(5L, 0L, ",_d", "raise ValueError: Cannot specify both ',' and '_'.")]
  [TestCase(5L, 0L, ".f", "raise ValueError: Format specifier missing precision")]
  [TestCase(5L, 0L, ".,f", "str '5.000,000'")]
  [TestCase(5L, 0L, "q", "raise ValueError: Unknown format code 'q' for object of type 'int'")]
  [TestCase(5L, 0L, "\u0001", "raise ValueError: Unknown format code '\\x1' for object of type 'int'")]
  [TestCase(5L, 0L, "\u00E9", "raise ValueError: Unknown format code '\\xe9' for object of type 'int'")]
  [TestCase(5L, 0L, "dd", "raise ValueError: Invalid format specifier 'dd' for object of type 'int'")]
  [TestCase(5L, 0L, "99999999999999999999d", "raise ValueError: Too many decimal digits in format string")]
  [TestCase(5L, 0L, "_n", "raise ValueError: Cannot specify '_' with 'n'.")]
  [TestCase(12345678L, 0L, "_x", "str 'bc_614e'")]
  [TestCase(-12345678L, 0L, "#_b", "str '-0b1011_1100_0110_0001_0100_1110'")]
  [TestCase(1234L, 0L, "010,d", "str '00,001,234'")]
  [TestCase(1234L, 0L, "=+10_d", "str '+    1_234'")]
  [TestCase(1L, 64L, "x", "str '10000000000000000'")]
  [TestCase(1L, 200L, "#o", "str '0o4000000000000000000000000000000000000000000000000000000000000000000'")]
  [TestCase(5L, 64L, "b", "str '1010000000000000000000000000000000000000000000000000000000000000000'")]
  [TestCase(255L, 0L, "#X", "str '0XFF'")]
  [TestCase(1234L, 0L, "*>+12,", "str '******+1,234'")]
  [TestCase(1L, 70L, ",", "str '1,180,591,620,717,411,303,424'")]
  [TestCase(7L, 0L, "%", "str '700.000000%'")]
  [TestCase(7L, 0L, ".2e", "str '7.00e+00'")]
  [TestCase(1L, 1100L, "f", "raise OverflowError: int too large to convert to float")]
  [TestCase(-3L, 0L, " d", "str '-3'")]
  [TestCase(3L, 0L, "-d", "str '3'")]
  [TestCase(0L, 0L, "#x", "str '0x0'")]
  [TestCase(-1L, 64L, "#x", "str '-0x10000000000000000'")]
  [TestCase(1234567L, 0L, "012_", "str '0_001_234_567'")]
  [TestCase(1234567L, 0L, "^+15,", "str '  +1,234,567   '")]
  [TestCase(1234L, 0L, "<08", "str '12340000'")]
  [TestCase(5L, 0L, "5d", "str '    5'")]
  [TestCase(12345L, 0L, "5d", "str '12345'")]
  [TestCase(1234567L, 0L, "5d", "str '1234567'")]
  [TestCase(42L, 0L, "\U0001F600^7", "str '\U0001F600\U0001F60042\U0001F600\U0001F600\U0001F600'")]
  [TestCase(42L, 0L, "0=8", "str '00000042'")]
  [TestCase(1L, 0L, ".2_f", "str '1.00'")]
  [TestCase(123456L, 0L, "_.3_f", "str '123_456.000'")]
  [TestCase(5L, 0L, ".2_,f", "raise ValueError: Cannot specify both ',' and '_'.")]
  [TestCase(5L, 0L, ".2,_f", "raise ValueError: Cannot specify both ',' and '_'.")]
  [TestCase(5L, 0L, "0", "str '5'")]
  [TestCase(-5L, 0L, "00", "str '-5'")]
  public void AnInt_IsFormattedAsCPythonDoes(long n, long k, string spec, string expected) => Assert.That(Run(Module, "fi", n, k, spec), Is.EqualTo(expected));

  [TestCase(0.125, ".2f", "str '0.12'")]
  [TestCase(2.5, ".0f", "str '2'")]
  [TestCase(0.375, ".2f", "str '0.38'")]
  [TestCase(1.5, ".0e", "str '2e+00'")]
  [TestCase(0.1, ".30f", "str '0.100000000000000005551115123126'")]
  [TestCase(5e-324, ".3g", "str '4.94e-324'")]
  [TestCase(1.7976931348623157e+308, ",.0f", "str '179,769,313,486,231,570,814,527,423,731,704,356,798,070,567,525,844,996,598,917,476,803,157,260,780,028,538,760,589,558,632,766,878,171,540,458,953,514,382,464,234,321,326,889,464,182,768,467,546,703,537,516,986,049,910,576,551,282,076,245,490,090,389,328,944,075,868,508,455,133,942,304,583,236,903,222,948,165,808,559,332,123,348,274,797,826,204,144,723,168,738,177,180,919,299,881,250,404,026,184,124,858,368'")]
  [TestCase(1e+22, "", "str '1e+22'")]
  [TestCase(1e+16, "", "str '1e+16'")]
  [TestCase(1e-05, "", "str '1e-05'")]
  [TestCase(1234.56789, "_.6_f", "str '1_234.567_890'")]
  [TestCase(1234.5, ".3,f", "str '1234.500'")]
  [TestCase(double.PositiveInfinity, "08.2f", "str '00000inf'")]
  [TestCase(double.NaN, "+", "str '+nan'")]
  [TestCase(double.NegativeInfinity, "=+10", "str '-      inf'")]
  [TestCase(-0.0, "z.1f", "str '0.0'")]
  [TestCase(-0.04, "z.1f", "str '0.0'")]
  [TestCase(-0.0, "z", "str '0.0'")]
  [TestCase(0.5, "#.0e", "str '5.e-01'")]
  [TestCase(100.0, "#g", "str '100.000'")]
  [TestCase(1e-07, "g", "str '1e-07'")]
  [TestCase(123456789.0, "g", "str '1.23457e+08'")]
  [TestCase(0.0001, ".3g", "str '0.0001'")]
  [TestCase(12.0, ".3", "str '12.0'")]
  [TestCase(1e+100, ".3", "str '1e+100'")]
  [TestCase(9.5, ".0f", "str '10'")]
  [TestCase(0.5, ".0f", "str '0'")]
  [TestCase(99.99, ".1f", "str '100.0'")]
  [TestCase(9.999, ".2e", "str '1.00e+01'")]
  [TestCase(0.0, "e", "str '0.000000e+00'")]
  [TestCase(1.0, ".0%", "str '100%'")]
  [TestCase(1e+300, "%", "str '100000000000000007629703079084894925347346855150656811701601734206211380288125794484142188964691784076639747577138548761372210387844799938291815611350519830750167649856488981626536368095414607314235151058373458986890825155659063617715863205282622390509284183439858617103083735673849899204570498157510656.000000%'")]
  [TestCase(3.0, "d", "raise ValueError: Unknown format code 'd' for object of type 'float'")]
  [TestCase(1.0, ",x", "raise ValueError: Cannot specify ',' with 'x'.")]
  [TestCase(1.5, "#", "str '1.5'")]
  [TestCase(1.0, "#", "str '1.0'")]
  [TestCase(2.0, ".0", "str '2e+00'")]
  [TestCase(1234.5678, ".2", "str '1.2e+03'")]
  [TestCase(1e-300, "e", "str '1.000000e-300'")]
  [TestCase(1e-300, "E", "str '1.000000E-300'")]
  [TestCase(double.NaN, "F", "str 'NAN'")]
  [TestCase(double.PositiveInfinity, "G", "str 'INF'")]
  [TestCase(-0.0, "", "str '-0.0'")]
  [TestCase(-0.0, "+.2f", "str '-0.00'")]
  [TestCase(1e+16, ".17g", "str '10000000000000000'")]
  [TestCase(0.1, ".17", "str '0.10000000000000001'")]
  [TestCase(123.456, "015,.2f", "str '0,000,000,123.46'")]
  [TestCase(-123.456, "=015,.2f", "str '-000,000,123.46'")]
  [TestCase(0.0001, "", "str '0.0001'")]
  [TestCase(0.0001, ".3", "str '0.0001'")]
  [TestCase(0.0001, "g", "str '0.0001'")]
  [TestCase(5e-05, ".0g", "str '5e-05'")]
  [TestCase(0.5, ".0g", "str '0.5'")]
  [TestCase(2.5, "g", "str '2.5'")]
  [TestCase(1000000000000000.0, "g", "str '1e+15'")]
  [TestCase(1e+16, "#.3g", "str '1.00e+16'")]
  [TestCase(3.14159, ".0", "str '3e+00'")]
  [TestCase(3.14159, "#.0", "str '3.e+00'")]
  [TestCase(0.0, "#", "str '0.0'")]
  [TestCase(1.25, ".1e", "str '1.2e+00'")]
  [TestCase(1.35, ".1e", "str '1.4e+00'")]
  [TestCase(-1.5, " .0f", "str '-2'")]
  [TestCase(1e+23, ".0f", "str '99999999999999991611392'")]
  [TestCase(1.1805916207174113e+21, ",.1f", "str '1,180,591,620,717,411,303,424.0'")]
  [TestCase(1.0, "<10%", "str '100.000000%'")]
  [TestCase(double.NaN, "010", "str '0000000nan'")]
  [TestCase(1.5, "\U0001F600^9.2f", "str '\U0001F600\U0001F6001.50\U0001F600\U0001F600\U0001F600'")]
  [TestCase(1.0, "z.0e", "str '1e+00'")]
  [TestCase(-1e-09, "z.3f", "str '0.000'")]
  [TestCase(-1e-09, "z.3e", "str '-1.000e-09'")]
  [TestCase(-1e-09, "z", "str '-1e-09'")]
  [TestCase(1.0, ".2_n", "raise ValueError: Cannot specify '_' with 'n'.")]
  public void AFloat_IsFormattedAsCPythonDoes(double x, string spec, string expected) => Assert.That(Run(Module, "ff", x, spec), Is.EqualTo(expected));

  [TestCase("abc", ".2", "str 'ab'")]
  [TestCase("\U0001F600bc", ".1", "str '\U0001F600'")]
  [TestCase("\U0001F600bc", ".3", "str '\U0001F600bc'")]
  [TestCase("ab", "\U0001F600^6", "str '\U0001F600\U0001F600ab\U0001F600\U0001F600'")]
  [TestCase("ab", "x<5", "str 'abxxx'")]
  [TestCase("ab", "+", "raise ValueError: Sign not allowed in string format specifier")]
  [TestCase("ab", " ", "raise ValueError: Space not allowed in string format specifier")]
  [TestCase("ab", "-", "raise ValueError: Sign not allowed in string format specifier")]
  [TestCase("ab", "z", "raise ValueError: Negative zero coercion (z) not allowed in string format specifier")]
  [TestCase("ab", "#", "raise ValueError: Alternate form (#) not allowed in string format specifier")]
  [TestCase("ab", "=5", "raise ValueError: '=' alignment not allowed in string format specifier")]
  [TestCase("ab", "05", "str 'ab000'")]
  [TestCase("ab", "d", "raise ValueError: Unknown format code 'd' for object of type 'str'")]
  [TestCase("ab", ",", "raise ValueError: Cannot specify ',' with 's'.")]
  [TestCase("ab", "_", "raise ValueError: Cannot specify '_' with 's'.")]
  [TestCase("ab", "\U0001F600", "raise ValueError: Unknown format code '\\x1f600' for object of type 'str'")]
  [TestCase("", ".0", "str ''")]
  [TestCase("abc", ".0", "str ''")]
  [TestCase("ab", "^5", "str ' ab  '")]
  [TestCase("ab", ">1", "str 'ab'")]
  [TestCase("ab", "s", "str 'ab'")]
  [TestCase("ab", ".5s", "str 'ab'")]
  [TestCase("ab", "3.1s", "str 'a  '")]
  [TestCase("ab", "\u00E9", "raise ValueError: Unknown format code '\\xe9' for object of type 'str'")]
  [TestCase("ab", "<", "str 'ab'")]
  [TestCase("ab", "ss", "raise ValueError: Invalid format specifier 'ss' for object of type 'str'")]
  [TestCase("ab", ".", "raise ValueError: Format specifier missing precision")]
  [TestCase("ab", ".x", "raise ValueError: Format specifier missing precision")]
  public void AStr_IsFormattedAsCPythonDoes(string s, string spec, string expected) => Assert.That(Run(Module, "fs", s, spec), Is.EqualTo(expected));

  [TestCase(true, "", "str 'True'")]
  [TestCase(false, "", "str 'False'")]
  [TestCase(true, "d", "str '1'")]
  [TestCase(false, ">5", "str '    0'")]
  [TestCase(true, "s", "raise ValueError: Unknown format code 's' for object of type 'bool'")]
  [TestCase(true, "#x", "str '0x1'")]
  [TestCase(true, ".1f", "str '1.0'")]
  [TestCase(false, "+", "str '+0'")]
  public void ABool_IsFormattedAsCPythonDoes(bool b, string spec, string expected) => Assert.That(Run(Module, "fb", b, spec), Is.EqualTo(expected));

  [TestCase(0L, "", "str '1'")]
  [TestCase(0L, ">4", "str '   1'")]
  [TestCase(1L, ">4", "str '   a'")]
  [TestCase(2L, ".2f", "str '2.50'")]
  [TestCase(3L, "", "str 'True'")]
  [TestCase(3L, "d", "str '1'")]
  [TestCase(4L, "", "str 'None'")]
  [TestCase(4L, ">4", "raise TypeError: unsupported format string passed to NoneType.__format__")]
  public void AValueOfSeveralTypes_IsFormattedByItsType(long n, string spec, string expected) => Assert.That(Run(Module, "fv", n, spec), Is.EqualTo(expected));

  /// <summary>The type <c>n</c> reads the locale, which the translation does not: it raises instead of guessing.</summary>
  [Test]
  public void TheTypeN_RaisesThatItIsNotSupported() {
    Assert.That(Run(Module, "fi", 5L, 0L, "n"), Does.StartWith("raise RuntimeError: the format type 'n'"));
    Assert.That(Run(Module, "ff", 1.5, "n"), Does.StartWith("raise RuntimeError: the format type 'n'"));
  }

  [Test]
  public void TheScenario_GivesCPythonsText()
    => Assert.That(Run(PythonSnippet.Module("def f(n: int, x: float) -> str:\n    return f'{n:+08_d}|{n:#06x}|{x:.2f}|{x:>10.3e}|{x:.1%}'\n"), "f", -1234L, 0.125),
      Is.EqualTo("str '-001_234|-0x4d2|0.12| 1.250e-01|12.5%'"));

  [TestCase("'{}{}'.format(n, s)", "str '-7ab'")]
  [TestCase("'{0}{0}'.format(n)", "str '-7-7'")]
  [TestCase("'{a}-{b}'.format(b=s, a=n)", "str '-7-ab'")]
  [TestCase("'{!r:>8}'.format(s)", "str \"    'ab'\"")]
  [TestCase("'{{}}'.format()", "str '{}'")]
  [TestCase("'{}'.format(None)", "str 'None'")]
  [TestCase("'{!s:^6}'.format(None)", "str ' None '")]
  [TestCase("'{!r}'.format(None)", "str 'None'")]
  [TestCase("'{0:{1}}'.format(n, '>5')", "str '   -7'")]
  [TestCase("'x{}y'.format(n)", "str 'x-7y'")]
  [TestCase("'{:}'.format(n)", "str '-7'")]
  [TestCase("'{0!s}'.format(n)", "str '-7'")]
  [TestCase("'{:{}}{}'.format(n, '>4', s)", "str '  -7ab'")]
  [TestCase("'{:{w}.{p}f}'.format(2.5, w=8, p=n + 9)", "str '    2.50'")]
  [TestCase("'{}'.format(n, s)", "str '-7'")]
  [TestCase("''.format()", "str ''")]
  [TestCase("'{0}{1}{0}'.format(s, n * 0.5)", "str 'ab-3.5ab'")]
  [TestCase("f'{None:}'", "str 'None'")]
  [TestCase("format(None)", "str 'None'")]
  [TestCase("format(n)", "str '-7'")]
  [TestCase("format(s, '')", "str 'ab'")]
  [TestCase("f'{n:{s}}'", "raise ValueError: Invalid format specifier 'ab' for object of type 'int'")]
  [TestCase("f'{s!r:>{-n}}'", "str \"   'ab'\"")]
  [TestCase("f'{n * 0.5!s:*^9}'", "str '**-3.5***'")]
  [TestCase("f'{n:+08_d}|{n:#06x}|{n * -0.125:.2f}|{n * -0.125:>10.3e}|{n * -0.125:.1%}'", "str '-000_007|-0x007|0.88| 8.750e-01|87.5%'")]
  public void AFieldOrATemplate_GivesCPythonsText(string body, string expected) => Assert.That(Body(body), Is.EqualTo(expected));

  /// <summary>The arguments of <c>str.format</c> are evaluated once each, in the order they are written, the unused ones too; the fields of an f-string in theirs.</summary>
  [TestCase("t = '{1}{0}{1}'.format(g(log, n), g(log, 2))", "str '252/2:52'")]
  [TestCase("t = '{0}'.format(n, g(log, 3))", "str '5/1:3'")]
  [TestCase("t = f'{g(log, n):>{g(log, 2)}}'", "str ' 5/2:52'")]
  public void TheArguments_AreEvaluatedOnceInOrder(string statement, string expected)
    => Assert.That(Run(PythonSnippet.Module(
      "def g(log: list[int], v: int) -> int:\n  log.append(v)\n  return v\n\n\n" +
      $"def f(n: int) -> str:\n  log: list[int] = []\n  {statement}\n  return t + '/' + str(len(log)) + ':' + ''.join([str(x) for x in log])\n"), "f", 5L),
      Is.EqualTo(expected));

  [TestCase("'{}{0}'.format(n, n)", "which raises ValueError: cannot switch from automatic field numbering to manual field specification")]
  [TestCase("'{0}{}'.format(n, n)", "which raises ValueError: cannot switch from manual field specification to automatic field numbering")]
  [TestCase("'{1}'.format(n)", "which raises IndexError: Replacement index 1 out of range for positional args tuple")]
  [TestCase("'{a}'.format()", "which raises KeyError: 'a'")]
  [TestCase("'{'.format()", "which raises ValueError: Single '{' encountered in format string")]
  [TestCase("'a}b'.format()", "which raises ValueError: Single '}' encountered in format string")]
  [TestCase("'}'.format()", "which raises ValueError: Single '}' encountered in format string")]
  [TestCase("'{!q}'.format(n)", "which raises ValueError: Unknown conversion specifier q")]
  [TestCase("'{!\\x01}'.format(n)", "which raises ValueError: Unknown conversion specifier \\x1")]
  [TestCase("'{!'.format(n)", "which raises ValueError: end of string while looking for conversion specifier")]
  [TestCase("'{!rx}'.format(n)", "which raises ValueError: expected ':' after conversion specifier")]
  [TestCase("'{!r'.format(n)", "which raises ValueError: unmatched '{' in format spec")]
  [TestCase("'{0'.format(n)", "which raises ValueError: expected '}' before end of string")]
  [TestCase("'{0[1'.format(s)", "which raises ValueError: expected '}' before end of string")]
  [TestCase("'{a{b}'.format(n)", "which raises ValueError: unexpected '{' in field name")]
  [TestCase("'{:{:{}}}'.format(n, n, n)", "which raises ValueError: Max string recursion exceeded")]
  [TestCase("'{:>'.format(n)", "which raises ValueError: unmatched '{' in format spec")]
  [TestCase("'{:{}'.format(n, n)", "which raises ValueError: unmatched '{' in format spec")]
  [TestCase("'{0.x}'.format(n)", "'str.format with an attribute or an item of a field' is not supported")]
  [TestCase("'{0[1]}'.format(s)", "'str.format with an attribute or an item of a field' is not supported")]
  [TestCase("'{!a}'.format(n)", "'str.format with the conversion !a' is not supported")]
  [TestCase("'{99999999999}'.format()", "'str.format with a field index beyond 2147483647' is not supported")]
  [TestCase("'{}'.format(*[n])", "error PLY1830: '*args and **kwargs in '{}'.format(*[n])' is not supported")]
  [TestCase("'{a}'.format(**{'a': n})", "error PLY1830")]
  [TestCase("'{:>3}'.format(None)", "'format() of None with a spec, which raises TypeError,' is not supported")]
  [TestCase("format(None, '>3')", "'format() of None with a spec, which raises TypeError,' is not supported")]
  [TestCase("f'{None:>3}'", "'format() of None with a spec, which raises TypeError,' is not supported")]
  [TestCase("format(n, 5)", "'format() with a spec of the type int, which raises TypeError,' is not supported")]
  [TestCase("format(n, spec='x')", "error PLY1802")]
  [TestCase("format(n, s, s)", "error PLY1802")]
  public void ATemplateOrSpecCPythonRefuses_IsRefusedAtImport(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals($"def f(n: int, s: str) -> str:\n  return {body}\n"), Has.Some.Contains(diagnostic));

  [TestCase("s.format(n)", "error PLY1822: string operation 'format' is not supported")]
  [TestCase("format([n], s)", "error PLY1822: string operation 'format() of a value of the type list[int]' is not supported")]
  [TestCase("f'{[n]:>3}'", "error PLY1822: string operation 'format() of a value of the type list[int]' is not supported")]
  [TestCase("format({n: n})", "error PLY1822: string operation 'str() of a value of the type dict[int, int]' is not supported")]
  [TestCase("f'{s!a:>3}'", "error PLY1822: string operation 'f-string conversion !a' is not supported")]
  public void AFormOutsideTheScope_IsRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals($"def f(n: int, s: str) -> str:\n  return {body}\n"), Has.Some.Contains(diagnostic));

}
