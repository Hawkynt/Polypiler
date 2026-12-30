using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's nullable types, <c>??</c> and <c>?.</c> (#4208), as PB-Compiler's docs/PB36-LANGUAGE.md ("Nullable
/// types", "Null-conditional access") specifies them: a record of <c>HasValue</c> and <c>Value</c>, read as a value
/// only when it holds one (error 5 otherwise), <c>x ?? d</c> as <c>IF(x.HasValue, x.Value, d)</c>. Every expected
/// value and message below, except where a case says otherwise, is what
/// <c>pbc --platform x64 --dialect pb36</c> (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints
/// for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicNullableTests {

  private static PowerBasicImportResult Import(string source, string dialect)
    => PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });

  private static string Run(string source) {
    var result = Import(source, "pb36");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    try {
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    } catch (IrExitException) {
      // END ends the program.
    }

    return PowerBasicRun.Normalized(host.Output);
  }

  private static void AssertRefused(string program, string dialect, string message) {
    var result = Import(program, dialect);
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("DIM age AS INTEGER?\nDIM k AS INTEGER\nk = -1\nage = 30\nPRINT age ?? k\nage = NOTHING\nPRINT age ?? k\nIF age.HasValue THEN PRINT age.Value\nage = 7\nDIM n%\nn% = age + 5\nPRINT n%\n", " 30\n-1\n 12")]
  [TestCase("DIM a AS LONG?\nON ERROR GOTO h\nDIM n&\nn& = a * 2\nPRINT \"after\"; n&\nEND\nh:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nafter 0")]
  [TestCase("DIM d AS DOUBLE?\nd = 1.5\nPRINT d ?? 0; d.HasValue\nd = NOTHING\nPRINT d ?? 2.25; d.HasValue\nPRINT d.Value\n", " 1.5 -1\n 2.25  0\n 1.5")]
  [TestCase("TYPE Point\n  X AS LONG\n  Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM r AS LONG\nr = p?.Y ?? -1\nPRINT r\np.HasValue = -1\np.Value.Y = 7\nr = p?.Y ?? -1\nPRINT r; p?.X\n", "-1\n 7  0")]
  [TestCase("DIM a??\nDIM b AS WORD?\na?? = 4\nPRINT b ?? a??\nb = 9\nPRINT b ?? a??\n", " 4\n 9")]
  [TestCase("DIM a AS INTEGER?\nIF a ?? 0 = 0 THEN PRINT \"empty\"\na = 3\nIF a > 2 THEN PRINT \"big\"\nPRINT a = 3\n", "empty\nbig\n-1")]
  [TestCase("DIM a AS INTEGER?\na = 40000\nPRINT a ?? 0\n", "-25536")]
  [TestCase("FUNCTION Hit%(n%)\n  PRINT \"hit\"\n  Hit% = n%\nEND FUNCTION\nDIM a AS INTEGER?\na = 1\nPRINT a ?? Hit%(2)\na = NOTHING\nPRINT a ?? Hit%(2)\n", " 1\nhit\n 2")]
  public void ANullable_HoldsAValueOrNothing(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>The empty nullable is found where it is read: after what stands before it in the statement, and only where that side is evaluated.</summary>
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a AS INTEGER?\nON ERROR GOTO H\nn% = F%(1) + a\nPRINT \"x\"; n%\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "F 1\nerr 5\nx 0")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a AS INTEGER?\nON ERROR GOTO H\nn% = a + F%(1)\nPRINT \"x\"; n%\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nx 0")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a AS INTEGER?\nON ERROR GOTO H\nIF F%(0) > 0 AND a > 2 THEN PRINT \"y\" ELSE PRINT \"n\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "F 0\nerr 5")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nIF a.HasValue ANDALSO a > 2 THEN PRINT \"y\" ELSE PRINT \"n\"\na = 3\nIF a.HasValue ANDALSO a > 2 THEN PRINT \"y\" ELSE PRINT \"n\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "n\ny")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nIF a.HasValue = 0 ORELSE a > 2 THEN PRINT \"y\" ELSE PRINT \"n\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "y")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nn% = IF(a.HasValue, a + 1, 9)\nPRINT n%\na = 4\nn% = IF(a.HasValue, a + 1, 9)\nPRINT n%\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", " 9\n 5")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nIF n% = 0 THEN\n PRINT \"first\"\nELSEIF a = 1 THEN\n PRINT \"second\"\nEND IF\nPRINT \"end\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "first\nend")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nx% = 3\nGOTO L\nPRINT \"no\"\nL:\nx% = a\nPRINT x%\nn& = a * 2\nPRINT n&\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\n 3\nerr 5\n 0")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a AS INTEGER?\nDIM v%\nv% = 1\nPRINT F%(1) + (a ?? T%(v% + 1))\n", "F 1\n 4")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a AS INTEGER?\na = 5\nn% = a + W%\nPRINT n%\nFUNCTION W%\n SHARED a\n a = 7\n W% = 1\nEND FUNCTION\n", " 6")]
  [TestCase("DIM a AS INTEGER?\na = 5\nn% = W% + a\nPRINT n%\nFUNCTION W%\n SHARED a\n a = 7\n W% = 1\nEND FUNCTION\n", " 8")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\na = 5\nn% = W% + a\nPRINT n%\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\nFUNCTION W%\n SHARED a\n a = NOTHING\n W% = 1\nEND FUNCTION\n", "err 5\n 0")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nDIM x%(9)\nx%(2) = F%(1) + a\nPRINT x%(2)\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\nFUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\n", "F 1\nerr 5\n 0")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nx% = 3\nSELECT CASE x%\nCASE a + 1\n PRINT \"one\"\nCASE 3\n PRINT \"three\"\nEND SELECT\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nx% = 3\nSELECT CASE x%\nCASE 3\n PRINT \"three\"\nCASE a + 1\n PRINT \"one\"\nEND SELECT\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "three")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\ni% = 0\nDO\n i% = i% + 1\n IF i% = 2 THEN a = 2\nLOOP UNTIL i% > 1 ANDALSO a > 1\nPRINT i%\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", " 2")]
  [TestCase("DIM a AS INTEGER?\na = 0\nDO\n a = a + 1\n IF a = 2 THEN ITERATE DO\n PRINT \"x\"\nLOOP UNTIL a >= 4\nPRINT a ?? 0\n", "x\nx\nx\n 4")]
  [TestCase("DIM a AS INTEGER?\na = 0\nDO WHILE a < 9\n a = a + 1\n IF a = 3 THEN EXIT DO\nLOOP\nPRINT a ?? 0\n", " 3")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nFOR i% = 1 TO a + 1\n PRINT i%\nNEXT\nPRINT \"end\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nend")]
  [TestCase("DIM a AS INTEGER?\nON ERROR RESUME NEXT\nn% = 4\nn% = a + 1\nPRINT ERR; n%\n", " 5  4")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nGOSUB L\nPRINT \"back\"\nEND\nL:\nn% = a + 1\nPRINT \"in\"\nRETURN\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nin\nback")]
  [TestCase("ON ERROR GOTO H\nS\nPRINT \"after\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\nSUB S\n LOCAL a AS INTEGER?\n n% = a + 1\n PRINT \"in\"\nEND SUB\n", "err 5\nafter")]
  public void TheCheck_RunsWhereTheValueIsRead(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Values, copies, comparisons and the common type of <c>??</c>.</summary>
  [TestCase("DIM a AS INTEGER?\nDIM b AS INTEGER?\nb = 6\nPRINT a ?? (b ?? 1)\n", " 6")]
  [TestCase("DIM a AS INTEGER?\nFUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\na = 5\nPRINT a ?? F%(2); a + 1\n", " 5  6")]
  [TestCase("DIM a AS INTEGER?\nPRINT a ?? 1 + 2; (a ?? 1) + 2; a ?? 0 = 0; (a ?? 0) = 0\n", " 3  3 -1 -1")]
  [TestCase("DIM a AS INTEGER?\na = 5\nPRINT a ?? 1 AND 3; (a ?? 1) AND 3\n", " 5  1")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS LONG?\na = 3\nb = 70000\nPRINT a + b; a < b; a = b\n", " 70003 -1  0")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS INTEGER?\na = 3\nb = 3\nPRINT a = b; a <> b\n", "-1  0")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nDIM b AS INTEGER?\nPRINT a = b\nPRINT \"z\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nz")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS INTEGER?\na = 4\nb = a\nPRINT b ?? 1\na = NOTHING\nb = a\nPRINT b ?? 1; b.Value\n", " 4\n 1  4")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nn% = 3\nn% = a\nPRINT n%\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\n 3")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS INTEGER?\na = b ?? 3\nPRINT a ?? 1\n", " 3")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS INTEGER?\na = 4\nb = IF(a.HasValue, 7, 8)\nPRINT b ?? 1\n", " 7")]
  [TestCase("DIM a AS INTEGER?\na = 3\na = a + 1\nPRINT a ?? 0\n", " 4")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS INTEGER?\na = 3\nSWAP a, b\nPRINT a ?? 0; b ?? 0\n", " 0  3")]
  [TestCase("DIM a AS INTEGER?\na = 3\nPRINT LEN(a)\n", " 4")]
  [TestCase("DIM a AS INTEGER?\na = 32767\nPRINT a + 1\n", " 32768")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a AS INTEGER?\nDIM v%\nv% = 1\na = T%(v% + 1)\nPRINT a ?? 0; v%\n", " 3  1")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a AS INTEGER?\nDIM x%(9)\nx%(3) = 8\nv% = 1\na = x%(T%(v% + 1))\nPRINT a ?? 0; v%\n", " 8  1")]
  [TestCase("DIM a AS INTEGER?\nx% = 6\ny% = 3\nDIM b = a ?? (x% AND y%)\nb = 40000\nPRINT b\n", "-25536")]
  [TestCase("DIM a AS INTEGER?\nDIM b = a ?? 1&\nb = 40000\nPRINT b\n", " 40000")]
  [TestCase("DIM a AS BYTE?\nDIM b = a ?? 1?\nb = 300\nPRINT b\n", " 44")]
  [TestCase("TYPE R\n v AS BYTE\nEND TYPE\nDIM a AS R?\nDIM b = a?.v\nb = 40000\nPRINT b\n", "-25536")]
  [TestCase("TYPE R\n v AS BYTE\nEND TYPE\nDIM a AS R?\nx? = 3\nDIM b = a?.v ?? x?\nb = 300\nPRINT b\n", " 44")]
  [TestCase("DIM a AS INTEGER?\nDIM w AS WORD\nw = 65535\nPRINT a ?? w\n", " 65535")]
  [TestCase("DIM a AS DWORD?\nPRINT a ?? -1\n", " 4294967295")]
  [TestCase("DIM a AS SINGLE?\nPRINT a ?? 1.123456789#\n", " 1.123456789")]
  [TestCase("DIM a AS DOUBLE?\nPRINT LEN(a); SIZEOF(a)\n", " 10  10")]
  [TestCase("DIM s AS STRING?\nPRINT SIZEOF(s)\n", " 4")]
  [TestCase("DIM s AS STRING?\nPRINT LEN(s)\n", " 4")]
  [TestCase("TYPE R\n s AS STRING\n n AS INTEGER\nEND TYPE\nDIM r AS R\nPRINT SIZEOF(r); LEN(r)\n", " 4  4")]
  [TestCase("DIM a AS INTEGER?\na = (NOTHING)\nPRINT a ?? 4\n", " 4")]
  [TestCase("DIM a AS INTEGER?\na = 3\na = Nothing\nPRINT a.HasValue\n", " 0")]
  [TestCase("DIM a AS INTEGER?\nON ERROR GOTO H\nn% = a.Value + 1\nPRINT n%\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", " 1")]
  [TestCase("DIM a AS INTEGER?\nFOR i% = 1 TO a ?? 2\n PRINT i%\nNEXT\n", " 1\n 2")]
  [TestCase("DIM a AS INTEGER?\nIF a ?? 1 THEN PRINT \"t\"\nIF a ?? 0 THEN PRINT \"f\"\n", "t")]
  [TestCase("DIM a AS QUAD?\na = 5000000000\nPRINT a ?? 1; a + 1\n", " 5000000000  5000000001")]
  [TestCase("DIM a AS DWORD?\na = -1\nPRINT a ?? 1; a + 1\n", " 4294967295  4294967296")]
  [TestCase("DIM a AS BYTE?\na = 300\nPRINT a ?? 1\n", " 44")]
  public void ANullable_IsReadAndSet(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Locals, statics, shared ones, parameters, a blank before the mark.</summary>
  [TestCase("S\nS\nSUB S\n LOCAL a AS INTEGER?\n PRINT a ?? 1\n a = 2\n PRINT a ?? 1\nEND SUB\n", " 1\n 2\n 1\n 2")]
  [TestCase("S\nS\nSUB S\n STATIC a AS INTEGER?\n PRINT a ?? 1\n a = 2\nEND SUB\n", " 1\n 2")]
  [TestCase("S\nS\nSUB S\n DIM a AS INTEGER?\n PRINT a ?? 1\n a = 2\nEND SUB\n", " 1\n 1")]
  [TestCase("DIM a AS SHARED INTEGER?\na = 4\nS\nPRINT a ?? 1\nSUB S\n PRINT a ?? 1\n a = NOTHING\nEND SUB\n", " 4\n 1")]
  [TestCase("DIM a AS INTEGER?\na = 4\nS\nPRINT a ?? 1\nSUB S\n SHARED a AS INTEGER?\n PRINT a ?? 1\n a = NOTHING\nEND SUB\n", " 4\n 1")]
  [TestCase("DIM a AS INTEGER?\na = 4\nS\nPRINT a ?? 1\nSUB S\n SHARED a\n PRINT a ?? 1\n a = NOTHING\nEND SUB\n", " 4\n 1")]
  [TestCase("DIM a AS INTEGER?\na = 4\nPRINT G%\nFUNCTION G%\n SHARED a\n G% = a\nEND FUNCTION\n", " 4")]
  [TestCase("DIM a AS INTEGER?\na = 5\nP a\nPRINT a ?? 0\nSUB P(n AS INTEGER?)\n PRINT n ?? 1\n n = NOTHING\nEND SUB\n", " 5\n 0")]
  [TestCase("DIM a AS INTEGER?\na = 5\nP a\nPRINT a ?? 0\nSUB P(BYVAL n AS INTEGER?)\n PRINT n ?? 1\n n = NOTHING\nEND SUB\n", " 5\n 5")]
  [TestCase("DIM a AS LONG ?\na = 70000\nPRINT a ?? 0\n", " 70000")]
  [TestCase("DIM a AS INTEGER?, b AS LONG?\na = 1\nPRINT a ?? 5; b ?? 6\n", " 1  6")]
  [TestCase("DIM a AS INTEGER? = 5\nPRINT a ?? 0\n", " 5")]
  [TestCase("DIM a AS INTEGER?\na = 5\na% = 7\nPRINT a ?? 1; a%\n", " 5  7")]
  [TestCase("DIM a AS LONG  ?, b AS INTEGER ?\nb = 3\nPRINT a ?? 1; b ?? 1\n", " 1  3")]
  [TestCase("SUB P(n AS LONG ?)\n PRINT n ?? 4\nEND SUB\nDIM a AS LONG ?\nP a\n", " 4")]
  [TestCase("DIM a AS INTEGER ? = 5\nPRINT a ?? 0\n", " 5")]
  [TestCase("S 3\nSUB S(BYVAL n%)\n LOCAL a AS INTEGER?\n IF n% THEN a = n%: S n% - 1\n PRINT a ?? 9\nEND SUB\n", " 9\n 1\n 2\n 3")]
  [TestCase("P 5\nSUB P(nothing%)\n PRINT nothing%\nEND SUB\n", " 5")]
  [TestCase("DIM a AS INTEGER?\nb% = nothing%\nPRINT b%\n", " 0")]
  [TestCase("nothing% = 5\nPRINT nothing%\n", " 5")]
  [TestCase("TYPE R\n Nothing AS INTEGER\nEND TYPE\nDIM r AS R\nr.Nothing = 4\nPRINT r.Nothing\n", " 4")]
  public void ANullable_IsDeclaredAnywhere(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A nullable of a <c>TYPE</c>: assigned, copied, compared, and <c>?.</c> on it, on an element and in parentheses.</summary>
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point\nq.X = 3\nq.Y = 4\np = q\nPRINT p?.X; p?.Y; p.HasValue\n", " 3  4 -1")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point\np.HasValue = -1\np.Value.X = 9\nq = p\nPRINT q.X\n", " 9")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point\np.HasValue = -1\np.Value.X = 9\nq = p.Value\nPRINT q.X\n", " 9")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point?\np.HasValue = -1\np.Value.X = 9\nq = p\nPRINT q?.X; q?.Y ?? 3\n", " 9  0")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nPRINT p?.X; p?.Y ?? 5\n", " 0  5")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\np.HasValue = -1\np.Value.X = 9\nPRINT p?.X + 1; 1 + p?.X\n", " 10  10")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nPRINT p?.X ?? 2 + 1; (p?.X ?? 2) + 1\n", " 3  3")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nPRINT p?.X * 2\nIF p?.X = 0 THEN PRINT \"z\"\n", " 0\nz")]
  [TestCase("TYPE D\n v AS DOUBLE\nEND TYPE\nDIM p AS D?\nPRINT p?.v; p?.v ?? 1.5\n", " 0  1.5")]
  [TestCase("TYPE Point\n X AS LONG\nEND TYPE\nDIM p(2) AS Point?\np(1).HasValue = -1\np(1).Value.X = 4\nPRINT p(1)?.X; p(2)?.X ?? 7\n", " 4  7")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\np.HasValue = -1\np.Value.X = 9\nPRINT (p)?.X\n", " 9")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\np.HasValue = -1\np.Value.X = 9\nS p\nPRINT p.Value.X\nSUB S(q AS Point?)\n PRINT q?.X\n q.Value.X = 1\nEND SUB\n", " 9\n 1")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point?\np.HasValue = -1\np.Value.X = 9\nSWAP p, q\nPRINT q?.X; p?.X\n", " 9  0")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nPRINT SIZEOF(p); LEN(p)\n", " 10  10")]
  [TestCase("TYPE N\n S AS STRING * 3\nEND TYPE\nDIM p AS N?\nPRINT \"[\"; p?.S ?? \"abcdef\"; \"]\"\n", "[abcdef]")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point\np = q\nPRINT p = q; q = p; p <> q\nq.X = 1\nPRINT p = q; q = p\n", "-1 -1  0\n 0  0")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\np.HasValue = -1\np.Value.X = 9\nPRINT (p) ?. X\n", " 9")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\np.HasValue = -1\np.Value.X = 9\nPRINT p ?.X\n", " 9")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\np.HasValue = -1\np.Value.X = 9\nPRINT p?. X; p?.X% \n", " 9  9")]
  [TestCase("DIM a AS INTEGER?\na = 4\nPRINT ((a)) ?? 5; (a) + 1\n", " 4  5")]
  [TestCase("DIM a AS INTEGER?\nPRINT (a) ?? 5\n", " 5")]
  [TestCase("TYPE R\n n AS INTEGER?\nEND TYPE\nDIM r AS R\nr.n.Value = 4\nr.n.HasValue = -1\nPRINT r.n ?? 3; r.n + 1\n", " 4  5")]
  public void ANullableType_IsItsTypeOnceItHoldsOne(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>pbc refuses these for x64, evaluates a subscript of <c>??</c> twice, or reads an empty <c>TYPE</c> without the error the specification asks for.</summary>
  [TestCase("DIM a AS INTEGER?\na = 4\nDIM b = a\nb = 40000\nPRINT b\n", "-25536")]
  [TestCase("DIM a AS INTEGER?\na = 5\nPRINT a\n", " 5")]
  [TestCase("DIM a AS INTEGER?\na = 5\nPRINT STR$(a)\n", " 5")]
  [TestCase("DIM a AS INTEGER?\na = 5\nSELECT CASE a\nCASE 5\n PRINT \"five\"\nEND SELECT\n", "five")]
  [TestCase("DIM a AS INTEGER?\na = 3\nFOR i% = 1 TO a\n PRINT i%\nNEXT\n", " 1\n 2\n 3")]
  [TestCase("DIM a AS INTEGER?\na = 5\nP a\nSUB P(BYVAL n%)\n PRINT n%\nEND SUB\n", " 5")]
  [TestCase("DIM a AS INTEGER?\na = 5\nP a\nPRINT a ?? 0\nSUB P(n%)\n n% = n% + 1\n PRINT n%\nEND SUB\n", " 6\n 5")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a(3) AS INTEGER?\na(F%(1)) = 5\nPRINT a(1) ?? 2\n", "F 1\n 5")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a(3) AS INTEGER?\na(F%(1)) = NOTHING\nPRINT a(1) ?? 2\n", "F 1\n 2")]
  [TestCase("FUNCTION F%(n%)\n PRINT \"F\"; n%\n F% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n n% = n% + 1\n T% = n%\nEND FUNCTION\nDIM a(3) AS INTEGER?\na(1).Value = 5\na(1).HasValue = -1\nPRINT a(F%(1)) ?? 2\n", "F 1\n 5")]
  [TestCase("DIM a(2) AS INTEGER?\na(1).HasValue = -1\na(1) = NOTHING\nPRINT a(1).HasValue\n", " 0")]
  [TestCase("DIM a(3) AS INTEGER?\na(1).Value = 5\na(1).HasValue = -1\na(2) = a(1)\nPRINT a(2) ?? 1\nDIM b AS INTEGER?\nb = a(1)\nPRINT b ?? 1\n", " 5\n 5")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS INTEGER?\nb = 6\nPRINT a ?? b\n", " 6")]
  [TestCase("DIM a AS INTEGER?\na = 0\nDO\n a = a + 1\n IF a = 2 THEN ITERATE DO\n PRINT a\nLOOP UNTIL a >= 4\n", " 1\n 3\n 4")]
  [TestCase("DIM a AS INTEGER?\na = 0\nDO WHILE a < 3\n PRINT a\n a = a + 1\nLOOP\nPRINT a ?? 7\n", " 0\n 1\n 2\n 3")]
  [TestCase("TYPE R\n n AS INTEGER?\nEND TYPE\nDIM r AS R?\nr.HasValue = -1\nr.Value.n.Value = 5\nr.Value.n.HasValue = -1\nPRINT r?.n ?? 3\n", " 5")]
  [TestCase("n% = 3\nDIM a(n%) AS LONG?\na(2) = 70000\nPRINT a(2) ?? 1; a(1) ?? 1\n", " 70000  1")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nON ERROR GOTO H\nDIM q AS Point\nq.X = 8\nq = p\nPRINT q.X\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\n 8")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nON ERROR GOTO H\nDIM q AS Point\nPRINT p = q\nPRINT \"z\"\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nz")]
  [TestCase("DIM s AS STRING?\ns = \"hi\"\nPRINT s = \"hi\"\n", "-1")]
  [TestCase("DIM s AS STRING?\ns = \"hi\"\nt$ = s\nPRINT t$\n", "hi")]
  public void WhatPbcDoesNotBuild_FollowsTheSpecification(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>pbc does not build a STRING? for x64 (PB-Compiler#1028); these follow the specification.</summary>
  [TestCase("DIM s AS STRING?\nPRINT s ?? \"none\"\ns = \"hi\"\nPRINT s ?? \"none\"\n", "none\nhi")]
  [TestCase("DIM s AS STRING?\nPRINT \"[\" + (s ?? \"none\") + \"]\"\n", "[none]")]
  [TestCase("DIM s AS STRING?\ns = \"hi\"\nPRINT LEN(s.Value)\n", " 2")]
  [TestCase("DIM s AS STRING?\ns = \"hi\"\nDIM t AS STRING?\nt = s\nPRINT t.HasValue; t.Value\n", "-1 hi")]
  [TestCase("TYPE N\n  S AS STRING * 3\nEND TYPE\nDIM p AS N?\nPRINT \"[\"; p?.S; \"]\"\n", "[]")]
  public void AStringNullable_FollowsTheSpecification(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("DIM a AS INTEGER?\nPRINT a??15\n", "pb36", "a '??' glued to a value is the WORD suffix in pb36: put a space before '??' to coalesce, e.g. a ?? 15")]
  [TestCase("DIM n AS INTEGER\nPRINT n ?? 1\n", "pb36", "'??' needs a nullable")]
  [TestCase("DIM age AS INTEGER?\nDIM k AS INTEGER\nk = -1\nage = 30\nPRINT age ?? k\nage = NOTHING\nPRINT age ?? k\nIF age.HasValue THEN PRINT age.Value\nage = 7\nDIM n%\nn% = age + 5\nPRINT n%\n", "pb35", "need the pb36 dialect")]
  [TestCase("DIM a AS INTEGER\nPRINT a ?? 1\n", "pb35", "need the pb36 dialect")]
  [TestCase("n% = NOTHING\nPRINT n%\n", "pb36", "NOTHING is only valid assigned to a nullable")]
  [TestCase("PRINT NOTHING\n", "pb36", "NOTHING is only valid assigned to a nullable")]
  [TestCase("DIM a AS INTEGER?\na = IF(1, 5, NOTHING)\nPRINT a ?? 1\n", "pb36", "NOTHING is only valid assigned to a nullable")]
  [TestCase("DIM a AS INTEGER?\nIF a = NOTHING THEN PRINT \"e\"\n", "pb36", "NOTHING is only valid assigned to a nullable")]
  [TestCase("P NOTHING\nSUB P(x!)\n PRINT x!\nEND SUB\n", "pb36", "NOTHING is only valid assigned to a nullable")]
  [TestCase("DIM a AS INTEGER?\na = NOTHING + 1\n", "pb36", "NOTHING is only valid assigned to a nullable")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point\nq = NOTHING\n", "pb36", "NOTHING is only valid assigned to a nullable")]
  [TestCase("DIM b(3) AS INTEGER?\nPRINT b(1)??5\n", "pb36", "a '??' glued to a value is the WORD suffix")]
  [TestCase("DIM a AS INTEGER?\nPRINT (a)??5\n", "pb36", "a '??' glued to a value is the WORD suffix")]
  [TestCase("PRINT \"x\"??\"y\"\n", "pb36", "a '??' glued to a value is the WORD suffix")]
  [TestCase("DIM s$\nPRINT s$ ?? \"x\"\n", "pb36", "needs a nullable")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM q AS Point\nPRINT q?.X\n", "pb36", "'?.' needs a nullable on its left")]
  [TestCase("DIM a AS INTEGER?\nPRINT a?.X\n", "pb36", "'?.X' needs a nullable of a TYPE")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nPRINT p?.Z\n", "pb36", "has no field 'Z'")]
  [TestCase("DIM a AS INTEGER?\nDIM b AS LONG?\nb = 70000\na = b\nPRINT a ?? 1\n", "pb36", "a LONG? is assigned to a INTEGER?")]
  [TestCase("DIM a AS INTEGER?\na = 3\nINCR a\nPRINT a ?? 0\n", "pb36", "INCR of a INTEGER?")]
  [TestCase("DIM a AS INTEGER?\nDECR a\n", "pb36", "DECR of a INTEGER?")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nPRINT p ?? 1\n", "pb36", "a record is no value here")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\np = 5\n", "pb36", "a POINT? is assigned something else")]
  [TestCase("TYPE Point\n X AS LONG\n Y AS LONG\nEND TYPE\nDIM p AS Point?\nPRINT p = 1\n", "pb36", "of a record and a value")]
  [TestCase("DIM a AS INTEGER?\nPRINT a ?? \"x\"\n", "pb36", "both numeric or both string")]
  [TestCase("DIM a AS LONG PTR ?\nPRINT 1\n", "pb36", "a nullable LONG PTR")]
  [TestCase("DIM a AS ASCIIZ * 4 ?\na = \"ab\"\nPRINT 1\n", "pb36", "a nullable ASCIIZ * n")]
  [TestCase("FUNCTION G(n%) AS INTEGER?\n IF n% THEN G = n%\nEND FUNCTION\nDIM r AS INTEGER?\nr = G(3)\nPRINT r ?? 9\nr = G(0)\nPRINT r ?? 9\n", "pb36", "the FUNCTION 'G' that returns a INTEGER?")]
  [TestCase("DIM a AS LONG ?\n", "pb35", "need the pb36 dialect")]
  [TestCase("PRINT (p)?.X\n", "pb35", "need the pb36 dialect")]
  public void AWrongNullable_IsRefused(string program, string dialect, string message)
    => AssertRefused(program, dialect, message);

  [Test]
  public void UnderPb35_NothingIsANameLikeAnother() {
    var result = Import("nothing = 5\nPRINT nothing\n", "pb35");
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    Assert.That(PowerBasicRun.Normalized(host.Output), Is.EqualTo(" 5"));
  }
}
