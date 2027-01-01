using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36 computes integer <c>+ - *</c> and negation exactly (#4166), of the narrowest of INTEGER, LONG and QUAD that
/// holds every result, where PowerBASIC 3.5 computes them in floating point; a QUAD wraps at 64 bits and a store
/// into a narrower type wraps. Every expected value below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program; the pb35 cases
/// show what does not change. pb36 also prints a <c>QUAD</c> with every digit (<c>ExactIntegerText</c>).
/// </summary>
[TestFixture]
public sealed class PowerBasicExactArithmeticTests {

  private static string Run(string source, string dialect = "pb36") {
    var result = PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    try {
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    } catch (IrExitException) {
      // END ends the program.
    }

    return PowerBasicRun.Normalized(host.Output);
  }

  private const string Variables = "DIM A%, B%, C%, N&, M&, L&, Q&&, R&&, W??, D???, Y?\n";

  [TestCase("A% = 30000 : B% = 30000\nPRINT A% * B%; A% + B%; A% - (-B%); -A% - B%\n", " 900000000  60000  60000 -60000")]
  [TestCase("A% = 32767 : PRINT A% + 1; A% * 2\n", " 32768  65534")]
  [TestCase("A% = -32768 : PRINT -A%; A% - 1; A% * A%\n", " 32768 -32769  1073741824")]
  [TestCase("A% = -32768 : C% = A% - 1 : PRINT C%\n", " 32767")]
  [TestCase("N& = 2147483647 : PRINT N& + 1; N& * N&; N& * 2\n", " 2147483648  4611686014132420609  4294967294")]
  [TestCase("N& = -2147483648 : PRINT -N&; N& - 1; N& * N&\n", " 2147483648 -2147483649  4611686018427387904")]
  [TestCase("N& = -2147483648 : L& = N& - 1 : PRINT L&\n", " 2147483647")]
  [TestCase("M& = 100000 : PRINT M& * M&\n", " 10000000000")]
  [TestCase("Q&& = 9223372036854775807 : PRINT Q&& - 1\n", " 9223372036854775806")]
  [TestCase("Q&& = 9223372036854775807\nPRINT Q&& + 1\n", "-9223372036854775808")]
  [TestCase("Q&& = -9223372036854775807 - 1\nPRINT -Q&&\n", "-9223372036854775808")]
  [TestCase("Q&& = 3037000500 : R&& = Q&& * Q&&\nPRINT R&&\n", "-9223372036709301616")]
  [TestCase("W?? = 65535 : PRINT W?? * W??; W?? + W??\n", " 4294836225  131070")]
  [TestCase("D??? = 4294967295 : PRINT D??? + 1\n", " 4294967296")]
  [TestCase("Y? = 255 : PRINT Y? * Y?; -Y?\n", " 65025 -255")]
  [TestCase("PRINT 32767 + 1; 2147483647 + 1; 46341 * 46341\n", " 32768  2147483648  2147488281")]
  [TestCase("A% = 30000\nPRINT STR$(A% * A%); A% * A% / 2; (A% * A%) \\ 7\n", " 900000000 450000000  128571428")]
  [TestCase("PRINT STR$(-(-32768))\n", " 32768")]
  public void IntegerArithmetic_IsExact(string program, string expected)
    => Assert.That(Run(Variables + program), Is.EqualTo(expected));

  private const string QuadText = "DIM Q&&, R&&\nQ&& = 9223372036854775807 : R&& = -9223372036854775807 - 1\nPRINT Q&&; R&&\nPRINT STR$(Q&&); STR$(12345678901234567&&)\nWRITE R&&, 5&&\n";

  [TestCase("pb36", " 9223372036854775807 -9223372036854775808\n 9223372036854775807 12345678901234567\n-9223372036854775808,5")]
  [TestCase("pb35", " 9.22337203685478E+18 -9.22337203685478E+18\n 9.22337203685478E+18 1.23456789012346E+16\n-9.22337203685478E+18,5")]
  public void AQuad_PrintsEveryDigitInPb36(string dialect, string expected)
    => Assert.That(Run(QuadText, dialect), Is.EqualTo(expected));

  [Test]
  public void Pb35_ComputesInFloatingPoint()
    => Assert.That(Run(Variables + "A% = 30000 : B% = 30000\nPRINT A% * B%\n", "pb35"), Is.EqualTo(" 9E+8"));

  [TestCase("pb36")]
  [TestCase("pb35")]
  public void OverflowChecks_KeepPowerBasic35sTyping(string dialect)
    => Assert.That(
      Run("$ERROR OVERFLOW ON\nON ERROR GOTO T\nDIM A%, B%, N&\nA% = 300 : B% = 300 : N& = 100000\nPRINT A% * B%\nPRINT N& * N&\nPRINT A% * 100\nEND\nT:\nPRINT \"err\"; ERR\nRESUME NEXT\n", dialect),
      Is.EqualTo("err 6\n 10000000000\n 30000"));
}
