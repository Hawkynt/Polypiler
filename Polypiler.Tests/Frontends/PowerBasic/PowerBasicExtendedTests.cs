using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>MKE$</c> and <c>CVE</c> (#4088): the ten bytes of an x87 extended real - the 64-bit significand with
/// its integer bit, the lowest byte first, then the sign and the 15-bit exponent - as PowerBASIC 3.50
/// PBC.EXE writes and reads them under DOSBox-X. An <c>EXT</c> is held in a double here, so <c>MKE$</c>
/// widens it exactly and <c>CVE</c> rounds the significand to nearest, ties to even. The expected values
/// are PBC.EXE's own, but for the ends of the range, the NaNs and the invalid encodings, which are what an
/// x87 unit gives for <c>FLD</c> and <c>FSTP</c>.
/// </summary>
[TestFixture]
public sealed class PowerBasicExtendedTests {

  private const string Hex = "SUB HX(s AS STRING)\nDIM i AS INTEGER, o AS STRING\nFOR i = 1 TO LEN(s): o = o + RIGHT$(\"0\" + HEX$(ASC(MID$(s, i, 1))), 2): NEXT\nPRINT o\nEND SUB\n";

  private static string Run(string source) => PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", Hex + source));

  [TestCase("x = 1", "0000000000000080FF3F")]
  [TestCase("x = -2.5", "00000000000000A000C0")]
  [TestCase("x = 0", "00000000000000000000")]
  [TestCase("x = CVD(MKL$(0) + MKL$(&H80000000))", "00000000000000000080")]
  [TestCase("x = 0.1#", "00D0CCCCCCCCCCCCFB3F")]
  [TestCase("x = 3", "00000000000000C00040")]
  [TestCase("x = CVD(MKL$(1) + MKL$(0))", "0000000000000080CD3B")]
  [TestCase("x = CVD(MKL$(-1) + MKL$(&H7FEFFFFF))", "00F8FFFFFFFFFFFFFE43")]
  [TestCase("x = CVD(MKL$(0) + MKL$(&H7FF00000))", "0000000000000080FF7F")]
  [TestCase("x = CVD(MKL$(0) + MKL$(&HFFF80000))", "00000000000000C0FFFF")]
  public void MkE_WritesTheTenBytesOfTheExtendedReal(string assignment, string bytes)
    => Assert.That(Run($"DIM x AS DOUBLE\n{assignment}\nHX MKE$(x)\n"), Is.EqualTo(bytes));

  [Test]
  public void MkE_IsTenBytes_AgainstEightForMkD()
    => Assert.That(Run("PRINT LEN(MKE$(1)); LEN(MKD$(1)); LEN(MKS$(1))\n"), Is.EqualTo(" 10  8  4"));

  [TestCase("MKL$(-1) + MKL$(-1) + MKI$(16383)", "0000000000000040")]
  [TestCase("MKL$(1024) + MKL$(&H80000000) + MKI$(16383)", "000000000000F03F")]
  [TestCase("MKL$(1024 + 2048) + MKL$(&H80000000) + MKI$(16383)", "020000000000F03F")]
  [TestCase("MKL$(0) + MKL$(&HC0000000) + MKI$(-16383)", "00000000000018C0")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(16383 + 1000)", "000000000000707E")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(32766)", "000000000000F07F")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(16383 - 1074)", "0100000000000000")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(16383 - 1075)", "0000000000000000")]
  [TestCase("MKL$(0) + MKL$(&HC0000000) + MKI$(16383 - 1075)", "0100000000000000")]
  [TestCase("MKL$(0) + MKL$(0) + MKI$(0)", "0000000000000000")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(32767)", "000000000000F07F")]
  [TestCase("MKL$(0) + MKL$(&HC0000000) + MKI$(32767)", "000000000000F87F")]
  public void CvE_RoundsTheSignificandToADouble(string bytes, string expected)
    => Assert.That(Run($"DIM d AS DOUBLE\nd = CVE({bytes})\nHX MKD$(d)\n"), Is.EqualTo(expected));

  // the expected bytes are what FLD of the ten bytes and FSTP to a double give on an x87 unit
  [TestCase("MKL$(1) + MKL$(&H80000000) + MKI$(16383 - 1075)", "0100000000000000", TestName = "{m}(just above half the smallest)")]
  [TestCase("MKL$(-1) + MKL$(-1) + MKI$(16383 - 1076)", "0000000000000000", TestName = "{m}(just below half the smallest)")]
  [TestCase("MKL$(-512) + MKL$(&HBFFFFFFF) + MKI$(16383 - 1074)", "0100000000000000", TestName = "{m}(just below one and a half times the smallest)")]
  [TestCase("MKL$(0) + MKL$(&HC0000000) + MKI$(16383 - 1074)", "0200000000000000", TestName = "{m}(tie to the even two)")]
  [TestCase("MKL$(-1024) + MKL$(&HDFFFFFFF) + MKI$(-17458)", "0300000000000080", TestName = "{m}(negative, just below a tie)")]
  [TestCase("MKL$(-1) + MKL$(-1) + MKI$(16383 - 1023)", "0000000000001000", TestName = "{m}(up to the smallest normal)")]
  [TestCase("MKL$(-1) + MKL$(-1) + MKI$(16383 + 1023)", "000000000000F07F", TestName = "{m}(up to infinity)")]
  [TestCase("MKL$(-1025) + MKL$(-1) + MKI$(16383 + 1023)", "FFFFFFFFFFFFEF7F", TestName = "{m}(the largest double)")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(0)", "0000000000000000", TestName = "{m}(exponent zero)")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(-32768)", "0000000000000080", TestName = "{m}(exponent zero, negative)")]
  public void CvE_RoundsASubnormalAndTheEndsOfTheRangeOnce(string bytes, string expected)
    => Assert.That(Run($"DIM d AS DOUBLE\nd = CVE({bytes})\nHX MKD$(d)\n"), Is.EqualTo(expected));

  [TestCase("MKL$(0) + MKL$(&H40000000) + MKI$(16383)", "000000000000F8FF", TestName = "{m}(significand without its integer bit)")]
  [TestCase("MKL$(0) + MKL$(0) + MKI$(32767)", "000000000000F8FF", TestName = "{m}(infinity without its integer bit)")]
  [TestCase("MKL$(2048) + MKL$(&HC0000000) + MKI$(32767)", "010000000000F87F", TestName = "{m}(payload of a NaN)")]
  [TestCase("MKL$(0) + MKL$(&HA0000000) + MKI$(-1)", "000000000000FCFF", TestName = "{m}(signalling NaN made quiet)")]
  [TestCase("MKL$(0) + MKL$(&H80000000) + MKI$(-1)", "000000000000F0FF", TestName = "{m}(negative infinity)")]
  public void CvE_ReadsNaNsAndInvalidEncodingsAsTheX87Does(string bytes, string expected)
    => Assert.That(Run($"DIM d AS DOUBLE\nd = CVE({bytes})\nHX MKD$(d)\n"), Is.EqualTo(expected));

  [Test]
  public void CvE_ReadsFromAPosition_AndIsError5WhereFewerThanTenBytesFollow()
    => Assert.That(
      Run("ON ERROR GOTO T\nPRINT CVE(\"xy\" + MKE$(3), 3)\nPRINT CVE(\"xy\" + MKE$(3), 4)\nEND\nT:\nPRINT \"ERR\"; ERR\nEND\n"),
      Is.EqualTo(" 3 \nERR 5").Or.EqualTo(" 3\nERR 5"));

  [Test]
  public void MkE_OfASignallingNaN_IsTheQuietOne()
    => Assert.That(Run("DIM x AS DOUBLE\nx = CVD(MKL$(1) + MKL$(&H7FF00000))\nHX MKE$(x)\n"), Is.EqualTo("00080000000000C0FF7F"));

  [TestCase(1)]
  [TestCase(-2.5)]
  [TestCase(1e-310)]
  [TestCase(1.7976931348623157e308)]
  public void CvE_OfMkE_GivesTheValueBack(double value)
    => Assert.That(Run($"DIM x AS DOUBLE\nx = {value.ToString("R", System.Globalization.CultureInfo.InvariantCulture).Replace("E", "D")}\nPRINT CVE(MKE$(x)) = x\n"), Is.EqualTo("-1"));

  [TestCase("\"abc\"", "ERR 5")]
  [TestCase("STRING$(9, 0)", "ERR 5")]
  [TestCase("STRING$(10, 0)", " 0")]
  public void CvE_OfFewerThanTenBytes_IsError5(string text, string expected)
    => Assert.That(Run($"ON ERROR GOTO T\nd# = CVE({text})\nPRINT d#\nEND\nT:\nPRINT \"ERR\"; ERR\nEND\n"), Is.EqualTo(expected));

}
