using System;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>The PowerBASIC printer and the reader of what it prints: every form, read back as itself, and what neither takes.</summary>
[TestFixture]
public sealed class PowerBasicSyntaxTests {

  private sealed record PbUnknownExpression : PbExpression;

  private sealed record PbUnknownStatement : PbStatement;

  private sealed record PbUnknownDeclaration : PbDeclaration;

  [TestCase("a + b * c")]
  [TestCase("(a + b) * c")]
  [TestCase("a - (b - c)")]
  [TestCase("a - (-b)")]
  [TestCase("-(-a)")]
  [TestCase("-a ^ 2")]
  [TestCase("a ^ (-2)")]
  [TestCase("NOT a AND b")]
  [TestCase("NOT (a AND b)")]
  [TestCase("(a AND b) OR c")]
  [TestCase("a AND b AND c")]
  [TestCase("(a OR b) XOR c")]
  [TestCase("a \\ b MOD c")]
  [TestCase("a / b")]
  [TestCase("a <> b")]
  [TestCase("a <= b")]
  [TestCase("a >= b")]
  [TestCase("a > b")]
  [TestCase("F&(a, b(1), c())")]
  [TestCase("G()")]
  [TestCase("r.x.y")]
  [TestCase("Point(1).x")]
  [TestCase("\"text\" + CHR$(34)")]
  [TestCase("&HFF&")]
  [TestCase("&H80000000&")]
  [TestCase("&HFFFF%")]
  [TestCase("&HFF?")]
  [TestCase("&HFFFF??")]
  [TestCase("&HFFFFFFFF???")]
  [TestCase("&HFFFFFFFFFFFFFFFF&&")]
  [TestCase("&H1F")]
  [TestCase("12%")]
  [TestCase("-12&")]
  [TestCase("2.5#")]
  [TestCase("-0.5!")]
  [TestCase("1E+300#")]
  [TestCase("1E-05#")]
  [TestCase("a - 2")]
  [TestCase("x$")]
  [TestCase("18446744073709551615")]
  [TestCase("(a < 0) <> 0")]
  [TestCase("a <> (b = c)")]
  [TestCase("a + b < c")]
  public void Expression_ReadsBackAsItself(string text)
    => Assert.That(PbPrinter.Print(PbSyntaxReader.Expression(text)), Is.EqualTo(text));

  /// <summary>PB-Compiler's pb36 reads <c>a &lt; 0 &lt;&gt; 0</c> as the chain <c>a &lt; 0 AND 0 &lt;&gt; 0</c>, so a comparison of a comparison is parenthesized.</summary>
  [Test]
  public void AComparisonOfAComparison_IsParenthesized()
    => Assert.That(PbPrinter.Print(new PbBinary(new PbBinary(new PbName("a"), "<", new PbInteger(0)), "<>", new PbInteger(0))), Is.EqualTo("(a < 0) <> 0"));

  [Test]
  public void NegativeZero_IsParenthesizedAsAnOperand()
    => Assert.That(PbPrinter.Print(new PbBinary(new PbName("a"), "*", new PbFloat(-0.0, false))), Is.EqualTo("a * (-0#)"));

  [Test]
  public void Negation_OfANegativeLiteral_IsParenthesized()
    => Assert.That(PbPrinter.Print(new PbUnary("-", new PbInteger(-1))), Is.EqualTo("-(-1)"));

  [Test]
  public void NumberThatStartsWithItsPoint_IsReadAsANumber_AndAPointBeforeALetterAsAMember()
    => Assert.That(PbPrinter.Print(PbSyntaxReader.Statements("a = .5 + b.E\n")), Is.EqualTo("a = 0.5# + b.E\n"));

  [Test]
  public void SingleLiteral_IsWrittenWithItsOwnDigits()
    => Assert.That(PbPrinter.Print(new PbFloat(0.1f, true)), Is.EqualTo("0.1!"));

  [TestCase("LOCAL a AS LONG, b() AS DOUBLE, c(0 TO 9) AS BYTE")]
  [TestCase("a = 1")]
  [TestCase("PlyObj(h).Count = 0.5# + PlyObj(h).Back")]
  [TestCase("a(i) = b(i) + 1")]
  [TestCase("CALL Proc")]
  [TestCase("CALL Proc(a, b())")]
  [TestCase("IF a THEN\n  b = 1\nEND IF")]
  [TestCase("IF a THEN\n  b = 1\nELSEIF c THEN\n  b = 2\nELSE\n  b = 3\nEND IF")]
  [TestCase("SELECT CASE a\n  CASE 1, 2\n    b = 1\n  CASE 3\nEND SELECT")]
  [TestCase("SELECT CASE a\n  CASE ELSE\n    b = 1\nEND SELECT")]
  [TestCase("DO\n  a = a + 1\nLOOP")]
  [TestCase("DO WHILE a < 3\nLOOP")]
  [TestCase("DO UNTIL a < 3\nLOOP")]
  [TestCase("DO\nLOOP WHILE a < 3")]
  [TestCase("DO\nLOOP UNTIL a < 3")]
  [TestCase("EXIT DO")]
  [TestCase("ITERATE")]
  [TestCase("GOTO Again")]
  [TestCase("Again:")]
  [TestCase("REDIM a(0 TO n - 1)")]
  [TestCase("REDIM PRESERVE a(0 TO n - 1)")]
  [TestCase("SHIFT LEFT a, 3")]
  [TestCase("SHIFT RIGHT a, n AND 31")]
  [TestCase("ERROR 5")]
  [TestCase("RESTORE")]
  [TestCase("READ a(i)")]
  [TestCase("PRINT a$")]
  [TestCase("PRINT a$;")]
  public void Statement_ReadsBackAsItself(string text)
    => Assert.That(PbPrinter.Print(PbSyntaxReader.Statements(text + "\n")), Is.EqualTo(text + "\n"));

  [Test]
  public void Module_ReadsBackAsItself() {
    const string text = "' Header\n'\n$ERROR BOUNDS ON\n\nDECLARE FUNCTION F&(BYVAL a AS LONG, b() AS BYTE)\nDECLARE SUB S()\nDIM t() AS SHARED LONG\nDIM g AS SHARED DOUBLE\n\n"
      + "FUNCTION F&(BYVAL a AS LONG, b() AS BYTE)\n  F& = a\nEND FUNCTION\n\nSUB S()\nEND SUB\n\nDATA 1, 2\n";
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)), Is.EqualTo(text));
  }

  /// <summary>A <c>$SEGMENT</c> stays where it stands, between procedures, where the other metastatements go to the top (#3707).</summary>
  [Test]
  public void Segment_ReadsBackInPlace() {
    const string text = "$ERROR BOUNDS ON\n\nDECLARE SUB S()\nDECLARE SUB T()\n\nSUB S()\nEND SUB\n\n$SEGMENT\n\nSUB T()\nEND SUB\n";
    var module = PbSyntaxReader.Module("M", text);
    Assert.That((module.Declarations[2] is PbSegment, module.Declarations[2].Leading.BlankLines, PbPrinter.Print(module)), Is.EqualTo((true, 1, text)));
  }

  [TestCase("FUNCTION F?()\nEND FUNCTION\n", "BYTE")]
  [TestCase("FUNCTION F??()\nEND FUNCTION\n", "WORD")]
  [TestCase("FUNCTION F???()\nEND FUNCTION\n", "DWORD")]
  [TestCase("FUNCTION F%()\nEND FUNCTION\n", "INTEGER")]
  [TestCase("FUNCTION F&()\nEND FUNCTION\n", "LONG")]
  [TestCase("FUNCTION F&&()\nEND FUNCTION\n", "QUAD")]
  [TestCase("FUNCTION F!()\nEND FUNCTION\n", "SINGLE")]
  [TestCase("FUNCTION F#()\nEND FUNCTION\n", "DOUBLE")]
  [TestCase("FUNCTION F##()\nEND FUNCTION\n", "EXT")]
  [TestCase("FUNCTION F$()\nEND FUNCTION\n", "STRING")]
  public void Procedure_TakesItsTypeFromItsSuffix(string text, string type)
    => Assert.That(PbSyntaxReader.Procedures("\n" + text)[0].Returns!.Name, Is.EqualTo(type));

  [TestCase("FUNCTION F()\nEND FUNCTION\n", "no type suffix")]
  [TestCase("LET a = 1\n", "FUNCTION or SUB")]
  [TestCase("SUB S()", "END SUB")]
  [TestCase("SUB S(a)\nEND SUB\n", "expected 'AS'")]
  [TestCase("SUB S(BYVAL a AS LONG b AS LONG)\nEND SUB\n", "expected ','")]
  [TestCase("SUB S() x\nEND SUB\n", "the end of the line")]
  [TestCase("SUB S(a( AS LONG)\nEND SUB\n", "expected ')'")]
  public void Procedures_RefuseWhatThePrinterDoesNotWrite(string text, string message)
    => Assert.That(() => PbSyntaxReader.Procedures(text), Throws.TypeOf<FormatException>().With.Message.Contains(message));

  [TestCase("IF a\nEND IF\n", "THEN at the end")]
  [TestCase("IF a THEN\n", "END IF")]
  [TestCase("IF a THEN\nELSE\n", "END IF")]
  [TestCase("DO\n", "LOOP")]
  [TestCase("DO FOREVER\nLOOP\n", "WHILE or UNTIL")]
  [TestCase("SELECT CASE a\nCASE 1\n", "END SELECT")]
  [TestCase("SELECT CASE a\nCASE 1 2\nEND SELECT\n", "the end of the line")]
  [TestCase("SHIFT UP a, 1\n", "expected 'RIGHT'")]
  [TestCase("LOCAL a(0 TO 1 AS LONG\n", "expected ')'")]
  [TestCase("LOCAL a AS LONG b\n", "the end of the line")]
  [TestCase("LOCAL 1 AS LONG\n", "expected a name, found '1'")]
  [TestCase("CALL\n", "expected an operand after CALL")]
  [TestCase("EXIT\n", "expected an operand after EXIT")]
  [TestCase("REDIM a(0 TO 1) x\n", "the end of the line")]
  [TestCase("REDIM PRESERVE\n", "an operand after PRESERVE")]
  [TestCase("CALL P(a\n", "expected ')'")]
  [TestCase("a = \"open\n", "has no end")]
  [TestCase("a = )\n", "expected an operand")]
  [TestCase("a = \n", "found the end")]
  [TestCase("a = b c\n", "the end of the line")]
  public void Statements_RefuseWhatThePrinterDoesNotWrite(string text, string message)
    => Assert.That(() => PbSyntaxReader.Statements(text), Throws.TypeOf<FormatException>().With.Message.Contains(message));

  [TestCase("DIM t( AS SHARED LONG\n", "expected ')'")]
  [TestCase("DIM t AS LONG\n", "expected 'SHARED'")]
  [TestCase("DIM t AS SHARED LONG x\n", "the end of the line")]
  public void Module_RefusesWhatThePrinterDoesNotWrite(string text, string message)
    => Assert.That(() => PbSyntaxReader.Module("M", text), Throws.TypeOf<FormatException>().With.Message.Contains(message));

  [Test]
  public void Printer_RefusesWhatPowerBasicCannotHold() {
    Assert.That(() => PbPrinter.Print(new PbString("\"")), Throws.ArgumentException.With.Message.Contains("CHR$(34)"));
    Assert.That(() => PbPrinter.Print(new PbFloat(double.NaN, false)), Throws.ArgumentException.With.Message.Contains("infinity"));
    Assert.That(() => PbPrinter.Print(new PbUnknownExpression()), Throws.ArgumentException);
    Assert.That(() => PbPrinter.Print([new PbUnknownStatement()]), Throws.ArgumentException);
    Assert.That(() => PbPrinter.Print(new PbUnknownDeclaration()), Throws.ArgumentException);
    Assert.That(() => PbPrinter.Precedence("**"), Throws.ArgumentException);
    Assert.That(PbPrinter.IsBinaryOperator("MOD"), Is.True);
  }

  [Test]
  public void Main_IsPrintedAtTheOutermostLevel()
    => Assert.That(PbPrinter.Print(new PbMain([new PbPrint(new PbString("hi"))]) { Leading = new PbTrivia(1, ["Main", ""]) }), Is.EqualTo("\n' Main\n'\nPRINT \"hi\"\n"));

  [Test]
  public void Printer_AndReader_RefuseNull() {
    Assert.That(() => PbPrinter.Print((PbModule)null!), Throws.ArgumentNullException);
    Assert.That(() => PbPrinter.Print((PbDeclaration)null!), Throws.ArgumentNullException);
    Assert.That(() => PbPrinter.Print((PbExpression)null!), Throws.ArgumentNullException);
    Assert.That(() => PbPrinter.Print((System.Collections.Generic.IReadOnlyList<PbStatement>)null!), Throws.ArgumentNullException);
    Assert.That(() => PbPrinter.Declare(null!), Throws.ArgumentNullException);
    Assert.That(() => PbSyntaxReader.Procedures(null!), Throws.ArgumentNullException);
    Assert.That(() => PbSyntaxReader.Statements(null!), Throws.ArgumentNullException);
    Assert.That(() => PbSyntaxReader.Expression(null!), Throws.ArgumentNullException);
    Assert.That(() => PbSyntaxReader.Module(null!, ""), Throws.ArgumentNullException);
    Assert.That(() => PbSyntaxReader.Module("M", null!), Throws.ArgumentNullException);
  }

}
