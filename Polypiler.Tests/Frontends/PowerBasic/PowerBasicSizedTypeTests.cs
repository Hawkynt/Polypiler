using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's sized type names (#4262), as PB-Compiler's docs/PB36-LANGUAGE.md ("Sized type names") specifies them:
/// <c>UINT8</c> to <c>INT64</c> name the classic scalars, the removed spellings are refused with their
/// replacement. Every expected value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicSizedTypeTests {

  private static PowerBasicImportResult Import(string source, string dialect)
    => PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });

  private static string Run(string source) {
    var result = Import(source, "pb36");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  [TestCase("DIM b AS uint8, i AS int16, w AS UINT16, l AS INT32, d AS uint32, q AS INT64\nb = 200 : i = -1000 : w = 65535 : l = -70000 : d = 4000000000 : q = -5\nPRINT b; i; w; l; d; q\nb = b + 100 : PRINT b\nTYPE R\n  a AS UINT8\n  c AS INT32\nEND TYPE\nDIM r AS R\nr.c = 7 : PRINT LEN(r); r.c\nint16 = 3 : PRINT int16\nFUNCTION F(BYVAL x AS UINT16) AS INT32\n  F = x * 2\nEND FUNCTION\nPRINT F(40000)\n", " 200 -1000  65535 -70000  4000000000 -5\n 44\n 5  7\n 3\n 80000")]
  [TestCase("TYPE SHORT\n  v AS INTEGER\nEND TYPE\nDIM s AS SHORT\ns.v = 4 : PRINT s.v\n", " 4")]
  [TestCase("DIM b AS uint8, i AS int16, d AS uint32\nb = 200\ni = -1000\nd = 4000000000\nPRINT b; i; d\n", " 200 -1000  4000000000")]
  public void ASizedName_NamesItsClassicType(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("SBYTE", "INT8")]
  [TestCase("SHORT", "INT16 (or INTEGER)")]
  [TestCase("DQUAD", "INT128")]
  [TestCase("QQUAD", "INT256")]
  [TestCase("OQUAD", "INT512")]
  [TestCase("DQWORD", "UINT128")]
  [TestCase("QQWORD", "UINT256")]
  [TestCase("OWORD", "UINT512")]
  public void ARemovedName_NamesItsReplacement(string name, string replacement) {
    var result = Import($"DIM s AS {name}\n", "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains($"{name} was removed in pb36: write {replacement}")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("DIM x AS UINT8, p AS UINT8 PTR\nx = 200\np = VARPTR32(x)\nPRINT @p\n@p = 7\nPRINT x\n", " 200\n 7")]
  [TestCase("DIM x AS UINT32, p AS UINT32 PTR\nx = 4000000000\np = VARPTR32(x)\nPRINT @p\n@p = 7\nPRINT x\n", " 4000000000\n 7")]
  [TestCase("DIM x AS INT64, p AS INT64 PTR\nx = -5000000000\np = VARPTR32(x)\nPRINT @p\n@p = 7\nPRINT x\n", "-5000000000\n 7")]
  [TestCase("DIM x AS INT16\nx = 3\nP x\nPRINT x\nSUB P(y AS INT16)\n y = -1000\nEND SUB\n", "-1000")]
  [TestCase("DIM a(3) AS INT16\na(2) = -1000\nP a()\nPRINT a(1); a(2)\nSUB P(b() AS INT16)\n b(1) = b(2)\nEND SUB\n", "-1000 -1000")]
  [TestCase("TYPE R\n a AS UINT8\n b(2) AS UINT8\n p AS UINT8 PTR\nEND TYPE\nDIM r AS R, q(1) AS R\nr.a = 200\nr.b(1) = 200\nq(1).a = r.b(1)\nPRINT r.a; r.b(1); q(1).a; LEN(r)\n", " 200  200  200  8")]
  [TestCase("TYPE R\n a AS UINT32\n b(2) AS UINT32\n p AS UINT32 PTR\nEND TYPE\nDIM r AS R, q(1) AS R\nr.a = 4000000000\nr.b(1) = 4000000000\nq(1).a = r.b(1)\nPRINT r.a; r.b(1); q(1).a; LEN(r)\n", " 4000000000  4000000000  4000000000  20")]
  [TestCase("TYPE R\n a AS INT64\n b(2) AS INT64\n p AS INT64 PTR\nEND TYPE\nDIM r AS R, q(1) AS R\nr.a = -5000000000\nr.b(1) = -5000000000\nq(1).a = r.b(1)\nPRINT r.a; r.b(1); q(1).a; LEN(r)\n", "-5000000000 -5000000000 -5000000000  36")]
  [TestCase("UNION U\n a AS INT16\n s AS STRING * 8\nEND UNION\nDIM u AS U\nu.s = \"ABCDEFGH\"\nPRINT u.a\n", " 16961")]
  [TestCase("REDIM a(2) AS INT16\na(1) = -1000\nREDIM PRESERVE a(4) AS INT16\nPRINT a(1); a(4)\n", "-1000  0")]
  [TestCase("P\nP\nSUB P\n STATIC x AS INT16\n LOCAL y AS INT16\n x = x + 1\n y = -1000\n PRINT x; y\nEND SUB\n", " 1 -1000\n 2 -1000")]
  [TestCase("DIM x AS INT16\nx = -1000\nP\nSUB P\n SHARED x AS INT16\n PRINT x\nEND SUB\n", "-1000")]
  [TestCase("DIM a(2) AS INT16\na(1) = -1000\nFOR EACH v IN a()\n PRINT v;\nNEXT\nPRINT\n", " 0 -1000  0")]
  [TestCase("DIM a() AS INT16 = {1, 2, -1000}\nPRINT a(2); UBOUND(a)\n", "-1000  2")]
  [TestCase("TYPE UINT16\n v AS SINGLE\nEND TYPE\nDIM s AS UINT16\ns.v = 1.5\nPRINT s.v\n", " 1.5")]
  public void ASizedName_StandsWhereverATypeDoes(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("UINT8", "BYTE", "200", " 200")]
  [TestCase("INT16", "INTEGER", "-1000", "-1000")]
  [TestCase("UINT16", "WORD", "65535", " 65535")]
  [TestCase("INT32", "LONG", "-70000", "-70000")]
  [TestCase("UINT32", "DWORD", "4000000000", " 4000000000")]
  [TestCase("INT64", "QUAD", "-5000000000", "-5000000000")]
  public void ASizedName_StandsInTheMembersOfAType(string sized, string classic, string value, string printed) {
    var record = $"TYPE R\n a AS {sized}\n";
    Assert.Multiple(() => {
      Assert.That(Run($"{record} SUB M(x AS {classic})\n  x = THIS.a\n END SUB\nEND TYPE\nDIM r AS R, q AS {sized}\nr.a = {value}\nr.M q\nPRINT q\n"), Is.EqualTo(printed), "a classic parameter takes a sized variable by reference");
      Assert.That(Run($"{record} SUB M(x AS {sized})\n  x = THIS.a\n END SUB\nEND TYPE\nDIM r AS R, q AS {classic}\nr.a = {value}\nr.M q\nPRINT q\n"), Is.EqualTo(printed), "a sized parameter takes a classic variable by reference");
      Assert.That(Run($"{record} FUNCTION F(y AS {classic}) AS {sized}\n  F = THIS.a + y\n END FUNCTION\nEND TYPE\nDIM r AS R, q AS {sized}\nq = 1\nr.a = 4\nPRINT r.F(q)\n"), Is.EqualTo(" 5"), "a result");
      Assert.That(Run($"{record} SUB M(x AS {sized}?)\n  THIS.a = x ?? 3\n END SUB\nEND TYPE\nDIM r AS R, q AS {classic}?\nq = {value}\nr.M q\nPRINT r.a\nq = NOTHING\nr.M q\nPRINT r.a\n"), Is.EqualTo(printed + "\n 3"), "a nullable parameter");
      Assert.That(Run($"TYPE R\n a AS LONG\n FUNCTION {sized} AS {sized}\n  {sized} = THIS.a\n END FUNCTION\nEND TYPE\nDIM r AS R\nr.a = 5\nPRINT r.{sized}\n"), Is.EqualTo(" 5"), "a member of the name");
    });
  }

  [TestCase(" SUB M(x AS SHORT)\n END SUB\nEND TYPE\n")]
  [TestCase(" FUNCTION F AS SHORT\n END FUNCTION\nEND TYPE\n")]
  [TestCase(" SUB M\n  PRINT SIZEOF(SHORT)\n END SUB\nEND TYPE\nDIM r AS R\nr.M\n")]
  public void ARemovedName_IsRefusedInTheMembersOfAType(string members) {
    var result = Import("TYPE R\n a AS LONG\n" + members, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("SHORT was removed in pb36: write INT16 (or INTEGER)")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("UINT8", "BYTE", "200", " 200")]
  [TestCase("INT16", "INTEGER", "-1000", "-1000")]
  [TestCase("UINT16", "WORD", "65535", " 65535")]
  [TestCase("INT32", "LONG", "-70000", "-70000")]
  [TestCase("UINT32", "DWORD", "4000000000", " 4000000000")]
  [TestCase("INT64", "QUAD", "-5000000000", "-5000000000")]
  public void ANullableOfASizedName_IsTheNullableOfItsClassicType(string sized, string classic, string value, string printed) {
    var declared = $"DIM x AS {sized}?, y AS {classic}?\n";
    Assert.Multiple(() => {
      Assert.That(Run($"{declared}x = {value}\ny = x\nPRINT y ?? 3\n"), Is.EqualTo(printed), "assigned to the classic one");
      Assert.That(Run($"{declared}y = {value}\nx = y\nPRINT x ?? 3\n"), Is.EqualTo(printed), "assigned from the classic one");
      Assert.That(Run($"{declared}y = {value}\nSWAP x, y\nPRINT x ?? 3; y ?? 4\n"), Is.EqualTo(printed + "  4"), "swapped");
      Assert.That(Run($"DIM x AS {sized}?\nx = {value}\nP x\nPRINT x ?? 3\nSUB P(y AS {classic}?)\n PRINT y ?? 3\n y = NOTHING\nEND SUB\n"), Is.EqualTo(printed + "\n 3"), "passed by reference");
      Assert.That(Run($"DIM x AS {sized}?\nx = {value}\nP\nSUB P\n SHARED x AS {classic}?\n PRINT x ?? 3\nEND SUB\n"), Is.EqualTo(printed), "shared");
    });
  }

  [Test]
  public void ANullableOfASizedName_IsTheScalarWhereATypeHasTheName()
    => Assert.That(Run("TYPE INT16\n v AS INTEGER\nEND TYPE\nDIM s AS INT16?, t AS INTEGER?\nt = 5\ns = t\nPRINT s ?? 1\n"), Is.EqualTo(" 5"));

  [Test]
  public void ANullableOfARemovedName_IsThatOfTheTypeOfTheName()
    => Assert.That(Run("TYPE SHORT\n v AS LONG\nEND TYPE\nDIM s AS SHORT?\nPRINT s?.v ?? 7\n"), Is.EqualTo(" 7"));

  [TestCase("DIM x AS INT32?, y AS INT16?\ny = 5\nx = y\n")]
  [TestCase("DIM x AS INT32?, y AS UINT32?\ny = 5\nx = y\n")]
  [TestCase("DIM x AS LONG?, y AS INT64?\ny = 5\nx = y\n")]
  public void NullablesOfTwoClassicTypes_StayApart(string program) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("type mismatch")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("PRINT SIZEOF(UINT8)\n", " 4")]
  [TestCase("SHORT = 5\nPRINT SIZEOF(SHORT)\n", " 4")]
  [TestCase("DIM SHORT AS QUAD\nPRINT SIZEOF(SHORT)\n", " 8")]
  [TestCase("PRINT SIZEOF(SHORT%)\n", " 2")]
  [TestCase("TYPE SHORT\n  v AS QUAD\nEND TYPE\nPRINT SIZEOF(SHORT)\n", " 8")]
  [TestCase("P 3\nSUB P(SHORT AS QUAD)\n  PRINT SIZEOF(SHORT)\nEND SUB\n", " 8")]
  [TestCase("DIM SHORT AS SHARED QUAD\nP\nSUB P\n  PRINT SIZEOF(SHORT)\nEND SUB\n", " 8")]
  public void SizeOf_AVariableOrATypeOfTheName_IsItsSize(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("PRINT SIZEOF(SHORT)\n")]
  [TestCase("PRINT SIZEOF(SHORT)\nSHORT = 5\n")]
  [TestCase("SHORT% = 1\nPRINT SIZEOF(SHORT)\n")]
  [TestCase("DIM SHORT(3) AS QUAD\nPRINT SIZEOF(SHORT)\n")]
  [TestCase("SHORT = 1\nP\nSUB P\n  PRINT SIZEOF(SHORT)\nEND SUB\n")]
  [TestCase("DIM p AS SHORT PTR\n")]
  [TestCase("DIM p AS SHORT?\n")]
  [TestCase("TYPE R\n  a AS SHORT\nEND TYPE\n")]
  [TestCase("SUB P(x AS SHORT)\nEND SUB\n")]
  public void ARemovedName_IsRefusedInEveryTypePosition(string program) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("SHORT was removed in pb36: write INT16 (or INTEGER)")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [Test]
  public void UnderPb35_SizeOfARemovedName_IsThatOfAVariable()
    => Assert.That(Import("PRINT SIZEOF(SHORT)\n", "pb35").Diagnostics, Is.Empty);

  [TestCase("DIM b AS UINT8\n", "pb36")]
  [TestCase("DIM s AS SHORT\n", "the type 'SHORT' is not declared")]
  public void UnderPb35_ASizedOrRemovedName_IsRefused(string program, string message) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }
}
