using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The statements and operators the differential battery of PB-Compiler used and the frontend did not read
/// (#2408) on the IR interpreter. <c>tests/fixtures/powerbasic/gaps/GAPS.BAS</c> checks them against
/// PB-Compiler's x64 build; these cases hold the boundaries and the refusals.
/// </summary>
[TestFixture]
public sealed class PowerBasicGapTests {

  private static string Run(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  private static void Refused(string program, string code, string message) {
    var exception = Assert.Catch(() => PowerBasicRun.Module("T.BAS", program))!;
    Assert.That(exception.Message, Does.Contain(code).And.Contain(message));
  }

  [TestCase("w% = 0 : BIT SET w%, 0 : PRINT w%", " 1")]
  [TestCase("w% = 0 : BIT SET w%, 14 : PRINT w%", " 16384")]
  [TestCase("w% = 0 : BIT SET w%, 15 : PRINT w%", "-32768")]
  [TestCase("w% = 0 : BIT SET w%, 16 : PRINT w%", " 0")]
  [TestCase("w% = 0 : BIT SET w%, -1 : PRINT w%", " 0")]
  [TestCase("w% = -1 : BIT RESET w%, 15 : PRINT w%", " 32767")]
  [TestCase("w% = 5 : BIT TOGGLE w%, 0 : BIT TOGGLE w%, 1 : PRINT w%", " 6")]
  [TestCase("b? = 0 : BIT SET b?, 7 : BIT SET b?, 8 : PRINT b?", " 128")]
  [TestCase("l& = 0 : BIT SET l&, 31 : PRINT l&", "-2147483648")]
  [TestCase("l& = 0 : BIT SET l&, 32 : PRINT l&", " 0")]
  [TestCase("DIM a%(2) : BIT SET a%(1), 2 : PRINT a%(1)", " 4")]
  public void Bit_ChangesOneBitInsideTheWidth(string program, string expected)
    => Assert.That(Run(program + "\n"), Is.EqualTo(expected));

  [Test]
  public void Bit_OfAField_ChangesTheField() {
    const string program = "TYPE T\nf AS INTEGER\nEND TYPE\nDIM r AS T\nBIT SET r.f, 4\nPRINT r.f\n";
    Assert.That(Run(program), Is.EqualTo(" 16"));
  }

  [Test]
  public void Bit_OfAParameter_ChangesTheCallersVariable() {
    const string program = "SUB S(v AS INTEGER)\nBIT SET v, 1\nEND SUB\nw% = 0\nS w%\nPRINT w%\n";
    Assert.That(Run(program), Is.EqualTo(" 2"));
  }

  [Test]
  public void Bit_OfAString_IsATypeMismatch()
    => Refused("s$ = \"a\"\nBIT SET s$, 1\n", "PLY1202", "BIT SET changes an integer");

  [Test]
  public void Records_CompareByteByByte() {
    const string program = "TYPE T\na AS INTEGER\nb AS STRING * 2\nEND TYPE\nDIM u AS T, v AS T, w(1) AS T\n"
      + "u.a = 1 : v.a = 1 : PRINT u = v; u <> v\nv.b = \"x\" : PRINT u = v; u <> v\nw(1) = u : PRINT w(1) = u\n";
    Assert.That(Run(program), Is.EqualTo("-1  0\n 0 -1\n-1"));
  }

  [Test]
  public void Records_OfTwoTypes_AreATypeMismatch()
    => Refused("TYPE A\nx AS INTEGER\nEND TYPE\nTYPE B\nx AS INTEGER\nEND TYPE\nDIM a AS A, b AS B\nPRINT a = b\n", "PLY1202", "type mismatch");

  [Test]
  public void Record_AgainstAValue_IsATypeMismatch()
    => Refused("TYPE A\nx AS INTEGER\nEND TYPE\nDIM a AS A\nPRINT a = 1\n", "PLY1202", "of a record and a value");

  [TestCase("PRINT SIZEOF(w%); SIZEOF(l&); SIZEOF(d#); SIZEOF(s$)", " 2  4  8  2")]
  [TestCase("TYPE T\na AS INTEGER\nb AS STRING * 3\nc AS DOUBLE\nEND TYPE\nDIM r AS T\nPRINT SIZEOF(r); SIZEOF(T); SIZEOF(r.b)", " 13  13  3")]
  [TestCase("TYPE I\na AS LONG\nEND TYPE\nTYPE O\ni AS I\nb AS BYTE\nEND TYPE\nPRINT SIZEOF(O)", " 5")]
  public void SizeOf_IsTheBytesTaken(string program, string expected)
    => Assert.That(Run(program + "\n"), Is.EqualTo(expected));

  [TestCase("PRINT CVI(MKI$(7) + MKI$(9), 3)", " 9")]
  [TestCase("PRINT CVI(MKI$(7), 0)", " 7")]
  [TestCase("PRINT CVI(MKI$(7), 2)", " 0")]
  [TestCase("PRINT CVL(\"x\" + MKL$(70000), 2)", " 70000")]
  [TestCase("PRINT CVD(\"ab\" + MKD$(1.5), 3)", " 1.5")]
  public void Cv_ReadsAtAPosition(string program, string expected)
    => Assert.That(Run(program + "\n"), Is.EqualTo(expected));

  [TestCase("DIM a(1 : 3)\na(3) = 4\nPRINT LBOUND(a); UBOUND(a); a(3)", " 1  3  4")]
  [TestCase("DIM DYNAMIC a(2)\nREDIM a(4)\nPRINT UBOUND(a)", " 4")]
  [TestCase("DIM STATIC a(2)\nPRINT UBOUND(a)", " 2")]
  [TestCase("DIM HUGE a(2) AS LONG\nPRINT UBOUND(a)", " 2")]
  [TestCase("DIM VIRTUAL a(1 TO 2) AS LONG\na(2) = 5\nPRINT a(2)", " 5")]
  public void Dim_TakesTheModifiersAndAColon(string program, string expected)
    => Assert.That(Run(program + "\n"), Is.EqualTo(expected));

  [TestCase("x = 3 : PRINT x > = 3; x < = 2; x < > 3; x <\t> 4", "-1  0  0 -1")]
  [TestCase("x = 3 : PRINT x >= 3; x < 4; x > 2", "-1 -1 -1")]
  [TestCase("x = 3 : PRINT x < -1; x > -1", " 0 -1")]
  public void Comparison_MayHaveABlankInside(string program, string expected)
    => Assert.That(Run(program + "\n"), Is.EqualTo(expected));

  [Test]
  public void Comparison_AtTheEndOfTheLine_IsASyntaxError()
    => Refused("PRINT 1 <   \n", "PLY1200", "expected an expression");

  [TestCase("Max.X = 3 : Max = 4 : PRINT Max.X; Max", " 3  4")]
  [TestCase("a.b.c% = 7 : PRINT a.b.c%; a.b.c", " 7  0")]
  [TestCase("SUB S\nn.v = 2\nPRINT n.v\nEND SUB\nS", " 2")]
  public void ANameWithAPeriod_IsOneVariable(string program, string expected)
    => Assert.That(Run(program + "\n"), Is.EqualTo(expected));

  [Test]
  public void ANameWithAPeriod_OfARecord_IsItsField() {
    const string program = "TYPE T\nX AS INTEGER\nEND TYPE\nDIM SHARED Max AS T\nSUB S\nMax.X = 9\nEND SUB\nS\nPRINT Max.X\n";
    Assert.That(Run(program), Is.EqualTo(" 9"));
  }

  [Test]
  public void AFieldThatIsNotThere_IsUnresolved()
    => Refused("TYPE T\nX AS INTEGER\nEND TYPE\nDIM r AS T\nr.Y = 1\n", "PLY1202", "has no field 'Y'");

  [TestCase("COMMON a%, b$\na% = 3 : b$ = \"x\"\nPRINT a%; b$\n", " 3 x")]
  [TestCase("COMMON x AS INTEGER, y AS STRING * 3\nPRINT LEN(x); LEN(y)\n", " 2  3")]
  [TestCase("COMMON a()\nDIM a(3)\na(3) = 2\nPRINT a(3)\n", " 2")]
  [TestCase("COMMON SHARED n%\nn% = 4\nS\nSUB S\nPRINT n%\nEND SUB\n", " 4")]
  [TestCase("COMMON n%\nn% = 4\nS\nSUB S\nPRINT n%\nEND SUB\n", " 0")]
  public void Common_DeclaresItsVariables(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("COMMON a%\nCHAIN \"B.EXE\"\n", "PLY1201", "CHAIN")]
  [TestCase("COMMON\n", "PLY1200", "")]
  public void Common_WithoutItsVariables_OrWithChain_IsRefused(string program, string code, string message)
    => Refused(program, code, message);

  [TestCase("SUB S\nx = INP(0)\nEND SUB\n", "INP")]
  public void Refusals_NameTheConstruct(string program, string construct)
    => Refused(program, "PLY1201", construct);
}
