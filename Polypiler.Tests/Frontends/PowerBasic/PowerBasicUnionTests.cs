using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>UNION</c> (#2358) on the IR interpreter: fields that share their bytes.
/// <c>tests/fixtures/powerbasic/lowlevel/UNIONS.BAS</c> checks them against PB-Compiler's x64 build.
/// </summary>
[TestFixture]
public sealed class PowerBasicUnionTests {

  private const string Cell = "UNION Cell\nl AS LONG\nw(1) AS WORD\nb(0 TO 3) AS BYTE\nEND UNION\n";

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

  [Test]
  public void Union_TakesTheBytesOfItsLargestField_AndStartsWithNuls()
    => Assert.That(Run(Cell + "UNION Wide\nb AS BYTE\nd AS DOUBLE\nEND UNION\nDIM c AS Cell, w AS Wide\nPRINT LEN(c); SIZEOF(w); c.l; w.b\n"), Is.EqualTo(" 4  8  0  0"));

  [Test]
  public void Fields_ShareTheirBytes()
    => Assert.That(Run(Cell + "DIM c AS Cell\nc.l = &H12345678\nPRINT HEX$(c.w(0)); \" \"; HEX$(c.w(1)); c.b(3)\n"), Is.EqualTo("5678 1234 18"));

  [Test]
  public void ElementOfAnArrayField_TakesASubscriptThatIsNoConstant()
    => Assert.That(Run(Cell + "DIM c AS Cell\nFOR i% = 0 TO 3 : c.b(i%) = i% + 1 : NEXT\nPRINT HEX$(c.l)\n"), Is.EqualTo("4030201"));

  [Test]
  public void ArrayField_OfTwoDimensions_HasTheFirstSubscriptFastest()
    => Assert.That(Run("UNION G\nl AS LONG\nm(1, 1) AS BYTE\nEND UNION\nDIM g AS G\ng.m(1, 0) = 1\nr% = 0\ng.m(r%, 1) = 2\nPRINT HEX$(g.l)\n"), Is.EqualTo("20100"));

  [Test]
  public void ArrayFieldOfATypeInAUnion_HasTheFirstSubscriptFastest()
    => Assert.That(Run("TYPE T\nm(1, 1) AS BYTE\nEND TYPE\nUNION G\nl AS LONG\nt AS T\nEND UNION\nDIM g AS G\ng.t.m(1, 0) = 1\ng.t.m(0, 1) = 2\ng.t.m(1, 1) = 3\nPRINT HEX$(g.l)\n"), Is.EqualTo("3020100"));

  [Test]
  public void RecordInAUnion_IsLaidAtItsOffsets() {
    const string program = "TYPE P\nlo AS WORD\nhi AS WORD\nEND TYPE\nUNION U\nl AS DWORD\np AS P\nEND UNION\nDIM u AS U\nu.l = 65538\nu.p.hi = 3\nPRINT u.p.lo; u.p.hi; u.l\n";
    Assert.That(Run(program), Is.EqualTo(" 2  3  196610"));
  }

  [Test]
  public void UnionInARecord_IsAFieldOfItsBytes() {
    const string program = Cell + "TYPE H\ntag AS BYTE\nc AS Cell\nEND TYPE\nDIM h AS H, k AS H\nh.c.w(1) = 1\nh.tag = 5\nk = h\nPRINT LEN(h); k.c.l; k.tag\n";
    Assert.That(Run(program), Is.EqualTo(" 5  65536  5"));
  }

  [Test]
  public void UnionInAUnion_IsReachedThroughBoth() {
    const string program = Cell + "UNION Outer\nc AS Cell\nq AS QUAD\nEND UNION\nDIM o AS Outer\no.c.b(1) = 1\nPRINT o.q; o.c.l\n";
    Assert.That(Run(program), Is.EqualTo(" 256  256"));
  }

  [Test]
  public void StringField_IsPaddedLikeAFixedString()
    => Assert.That(Run("UNION S\ns AS STRING * 4\nl AS LONG\nEND UNION\nDIM s AS S\ns.s = \"AB\"\nPRINT HEX$(s.l)\n"), Is.EqualTo("20204241"));

  [Test]
  public void UnionArray_StartsWithNuls_AndHoldsEachElement()
    => Assert.That(Run(Cell + "DIM us(2) AS Cell\nus(1).b(2) = 1\nPRINT us(0).l; us(1).l\n"), Is.EqualTo(" 0  65536"));

  [Test]
  public void Union_IsCopiedWhole()
    => Assert.That(Run(Cell + "DIM a AS Cell, b AS Cell\na.l = 7\nb = a\na.l = 8\nPRINT b.l; a.l\n"), Is.EqualTo(" 7  8"));

  [Test]
  public void Union_PassedToAProcedure_IsPassedByReference()
    => Assert.That(Run(Cell + "DIM c AS Cell\nSetIt c\nPRINT c.l\nSUB SetIt (x AS Cell)\nx.b(1) = 2\nEND SUB\n"), Is.EqualTo(" 512"));

  [Test]
  public void UnionField_PassedToAProcedure_IsACopy()
    => Assert.That(Run(Cell + "UNION Outer\nc AS Cell\nEND UNION\nDIM o AS Outer\nSetIt o.c\nPRINT o.c.l\nSUB SetIt (x AS Cell)\nx.b(1) = 2\nEND SUB\n"), Is.EqualTo(" 0"));

  [Test]
  public void DottedName_OfAUnion_IsAField()
    => Assert.That(Run(Cell + "DIM c AS Cell\nc.l = 1\nPRINT c.b(0)\n"), Is.EqualTo(" 1"));

  [TestCase(Cell + "DIM c AS Cell\nPRINT c.x\n", "PLY1202", "the UNION Cell has no field 'x'")]
  [TestCase(Cell + "DIM c AS Cell\nPRINT c.b\n", "PLY1202", "the array field 'b' takes subscripts")]
  [TestCase(Cell + "DIM c AS Cell\nPRINT c.b(1, 2)\n", "PLY1202", "the array field has 1 dimension(s), not 2")]
  [TestCase(Cell + "DIM c AS Cell\nx% = c\n", "PLY1202", "type mismatch: a Cell is assigned to a INTEGER")]
  [TestCase("UNION U\nl AS LONG\n", "PLY1200", "UNION has no END UNION")]
  public void Wrong_IsRefused(string program, string code, string message)
    => Refused(program, code, message);

}
