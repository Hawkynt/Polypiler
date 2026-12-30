using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// Pointers (#2358) on the IR interpreter: <c>VARPTR</c>, <c>VARSEG</c>, <c>VARPTR32</c>, <c>AS type PTR</c>,
/// <c>@p</c>, <c>@p[i]</c>, <c>@p.field</c> and a pointer passed <c>BYVAL</c> for a parameter passed by
/// reference. <c>tests/fixtures/powerbasic/lowlevel/POINTERS.BAS</c> checks them against PB-Compiler's x64 build.
/// </summary>
[TestFixture]
public sealed class PowerBasicPointerTests {

  private const string Point = "TYPE Pt\nX AS INTEGER\nY AS INTEGER\nEND TYPE\n";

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
  public void Deref_ReadsAndWritesTheVariableAPointerPointsAt()
    => Assert.That(Run("DIM p AS INTEGER PTR\nx% = 11\np = VARPTR32(x%)\nPRINT @p;\n@p = 42\nPRINT x%\n"), Is.EqualTo(" 11  42"));

  [Test]
  public void DerefWithAnIndex_ReachesTheElementsAfterIt() {
    const string program = "DIM p AS INTEGER PTR\nDIM a%(1 TO 5)\nFOR i% = 1 TO 5 : a%(i%) = i% * 10 : NEXT\np = VARPTR32(a%(1))\nPRINT @p[0]; @p[2];\n@p[4] = 99\nPRINT a%(5)\n";
    Assert.That(Run(program), Is.EqualTo(" 10  30  99"));
  }

  [Test]
  public void DerefOfARecordPointer_ReachesItsFields()
    => Assert.That(Run(Point + "DIM q AS Pt PTR, v AS Pt\nv.X = 7 : v.Y = -3\nq = VARPTR32(v)\nPRINT @q.X; @q.Y;\n@q.Y = 33\nPRINT v.Y\n"), Is.EqualTo(" 7 -3  33"));

  [Test]
  public void PointerArithmetic_MovesTheOffset()
    => Assert.That(Run("DIM p AS INTEGER PTR\nDIM a%(1)\na%(1) = 5\np = VARPTR32(a%(0))\np = p + 2\nPRINT @p\n"), Is.EqualTo(" 5"));

  [Test]
  public void VarsegAndVarptr_LetPeekReadTheBytesOfAVariable()
    => Assert.That(Run("w% = &H1234\nDEF SEG = VARSEG(w%)\nPRINT HEX$(PEEK(VARPTR(w%))); \" \"; HEX$(PEEK(VARPTR(w%) + 1)); \" \"; HEX$(PEEKI(VARPTR(w%)))\n"), Is.EqualTo("34 12 1234"));

  [Test]
  public void Varptr32_IsTheSegmentInTheHighWordAndTheOffsetInTheLowOne()
    => Assert.That(Run(Point + "DIM v AS Pt\np??? = VARPTR32(v.Y)\nPRINT p??? \\ 65536 = VARSEG(v); p??? AND 65535; VARPTR(v.Y) - VARPTR(v)\n"), Is.EqualTo("-1  2  2"));

  [Test]
  public void ElementsOfAnArray_HaveTheFirstSubscriptFastest() {
    const string program = "DIM g%(1 TO 3, 1 TO 4)\nb& = VARPTR(g%(1, 1))\nPRINT VARPTR(g%(2, 1)) - b&; VARPTR(g%(1, 2)) - b&\n";
    Assert.That(Run(program), Is.EqualTo(" 2  6"));
  }

  [Test]
  public void VarsegOfAnArrayLaidOverMemoryPastH7FFF_IsANegativeInteger()
    => Assert.That(Run("DIM a%(3) AT &HB800\nPRINT VARSEG(a%(0)); VARPTR(a%(2))\n"), Is.EqualTo("-18432  4"));

  [Test]
  public void PointerPassedByValue_ForAParameterByReference_PassesWhatItPointsAt() {
    const string program = "DIM p AS INTEGER PTR\nx% = 10\np = VARPTR32(x%)\nCALL Bump(BYVAL p)\nCALL Bump(BYVAL VARPTR32(x%))\nPRINT x%\nSUB Bump (v AS INTEGER)\nv = v + 1\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 12"));
  }

  [Test]
  public void NumberPassedByValue_ForAParameterByReference_IsACopy()
    => Assert.That(Run("x% = 10\nCALL Bump(BYVAL x%)\nPRINT x%\nSUB Bump (v AS INTEGER)\nv = v + 1\nEND SUB\n"), Is.EqualTo(" 10"));

  [Test]
  public void VariableInMemory_PassedByReference_IsWrittenBack()
    => Assert.That(Run("q& = VARPTR(x%)\nx% = 1\nBump x%\nPRINT x%\nSUB Bump (v AS INTEGER)\nv = v + 1\nEND SUB\n"), Is.EqualTo(" 2"));

  [Test]
  public void VariableInMemory_PassedByReferenceToAFunction_IsWrittenBackAfterItsValueIsTaken()
    => Assert.That(Run("q& = VARPTR(x%)\nx% = 1\nPRINT Twice%(x%) + x%\nFUNCTION Twice% (v AS INTEGER)\nv = v * 2\nTwice% = v\nEND FUNCTION\n"), Is.EqualTo(" 4"));

  [Test]
  public void RecordInMemory_PassedByReference_IsWrittenBackFieldByField()
    => Assert.That(Run(Point + "DIM v AS Pt\nq& = VARPTR(v)\nSetIt v\nDEF SEG = VARSEG(v)\nPRINT v.X; v.Y; PEEK(VARPTR(v) + 2)\nSUB SetIt (r AS Pt)\nr.X = 1 : r.Y = 2\nEND SUB\n"), Is.EqualTo(" 1  2  2"));

  [Test]
  public void FixedStringInMemory_StartsAsNuls_AndHoldsItsCharacters()
    => Assert.That(Run("DIM s AS STRING * 3\nDEF SEG = VARSEG(s)\nPRINT PEEK(VARPTR(s)); \"[\"; s; \"]\"\nMID$(s, 2) = \"x\"\nPRINT PEEK(VARPTR(s) + 1)\n"), Is.EqualTo(" 0 [\0\0\0]\n 120"));

  [Test]
  public void SharedVariableInMemory_IsReachedFromAProcedure() {
    const string program = "DIM SHARED n AS LONG\nn = 5\nShow\nSUB Show\nDIM p AS LONG PTR\np = VARPTR32(n)\n@p = @p + 1\nPRINT n\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 6"));
  }

  [Test]
  public void PointerParameter_PointsAsItsTypeSays()
    => Assert.That(Run("x& = 1\nSetIt VARPTR32(x&)\nPRINT x&\nSUB SetIt (BYVAL p AS LONG PTR)\n@p = 70000\nEND SUB\n"), Is.EqualTo(" 70000"));

  [Test]
  public void ArrayInMemory_IsAllocatedAnewByRedim_AndZeroedByErase() {
    const string program = "REDIM a%(2)\nq& = VARPTR(a%(0))\na%(1) = 3\nERASE a%\nPRINT a%(1);\na%(1) = 4\nREDIM a%(5)\nPRINT a%(1); UBOUND(a%)\n";
    Assert.That(Run(program), Is.EqualTo(" 0  0  5"));
  }

  [Test]
  public void ArraysInMemory_PastTheirMegabyteShare_AreError7()
    => Assert.That(Run("ON ERROR GOTO H\nDIM a?(0 TO 200000), b?(0 TO 100000)\nq& = VARPTR(a?(0)) + VARPTR(b?(0))\nPRINT \"no\"\nEND\nH:\nPRINT ERR\nEND\n"), Is.EqualTo(" 7"));

  [Test]
  public void RedimPreserve_OfTheLastDimension_KeepsTheElements() {
    const string program = "REDIM p%(1 TO 2, 10 TO 11)\np%(1, 10) = 11 : p%(2, 10) = 12 : p%(1, 11) = 21 : p%(2, 11) = 22\nREDIM PRESERVE p%(1 TO 2, 10 TO 13)\nPRINT p%(1, 10); p%(2, 10); p%(1, 11); p%(2, 11); p%(1, 12); p%(2, 13)\n";
    Assert.That(Run(program), Is.EqualTo(" 11  12  21  22  0  0"));
  }

  [Test]
  public void CodePointers_AreWhereGotoDwordAndGosubDwordGo() {
    const string program = "DIM g AS DWORD\ng = CODEPTR32(One)\nGOSUB DWORD g\nw?? = CODEPTR(Two)\nGOSUB DWORD w??\nPRINT \"after\"\ng = CODEPTR32(Tail)\nGOTO DWORD g\nPRINT \"never\"\nOne:\nPRINT \"one\"\nRETURN\nTwo:\nPRINT \"two\"\nRETURN\nTail:\nPRINT \"tail\"\n";
    Assert.That(Run(program), Is.EqualTo("one\ntwo\nafter\ntail"));
  }

  [Test]
  public void CodePointers_OfAProcedure_AreItsOwnLabels()
    => Assert.That(Run("S\nSUB S\ng& = CODEPTR32(L)\nGOSUB DWORD g&\nPRINT \"back\"\nEXIT SUB\nL:\nPRINT \"in\"\nRETURN\nEND SUB\n"), Is.EqualTo("in\nback"));

  [Test]
  public void GotoDword_OfAnAddressThatIsNoLabel_IsError5()
    => Assert.That(Run("ON ERROR GOTO H\nGOTO DWORD 123456\nPRINT \"never\"\nEND\nH:\nPRINT ERR\nEND\n"), Is.EqualTo(" 5"));

  [TestCase("x& = CODEPTR32(1)\n", "PLY1202", "CODEPTR32 takes a label")]
  [TestCase("L:\nx& = CODEPTR(L, 2)\n", "PLY1202", "CODEPTR takes a label")]
  [TestCase("x& = CODEPTR32(S)\nSUB S\nEND SUB\n", "PLY1201", "CODEPTR32 of 'S', which is no label of this procedure")]
  [TestCase("L:\nS\nSUB S\nx& = CODEPTR32(L)\nEND SUB\n", "PLY1201", "CODEPTR32 of 'L', which is no label of this procedure")]
  [TestCase("s$ = \"a\"\nx = VARPTR(s$)\n", "PLY1201", "VARPTR of a dynamic STRING")]
  [TestCase("S\nSUB S\nx% = 1\nPRINT VARSEG(x%)\nEND SUB\n", "PLY1201", "VARSEG of a variable of a procedure, a parameter, an EXT or a field of a UNION")]
  [TestCase("x## = 1\nPRINT VARPTR32(x##)\n", "PLY1201", "VARPTR32 of a variable of a procedure")]
  [TestCase("UNION U\nl AS LONG\nEND UNION\nDIM u AS U\nPRINT VARPTR(u.l)\n", "PLY1201", "VARPTR of a variable of a procedure")]
  [TestCase("PRINT VARPTR(1)\n", "PLY1202", "VARPTR takes a variable, an element of an array or a field")]
  [TestCase("PRINT VARPTR(a, b)\n", "PLY1202", "VARPTR takes 1 argument(s), not 2")]
  [TestCase("x& = 1\nPRINT @x&\n", "PLY1202", "'x' is no pointer: @ takes a variable declared AS type PTR")]
  [TestCase("DIM p AS STRING PTR\nPRINT @p\n", "PLY1201", "a pointer to a STRING")]
  [TestCase(Point + "DIM q AS Pt PTR\nPRINT @q\n", "PLY1202", "a record is no value here")]
  [TestCase("DIM p AS Nope PTR\n", "PLY1202", "the type 'NOPE' is not declared")]
  [TestCase("TYPE A\n  pb AS B PTR\nEND TYPE\nTYPE B\n  v AS LONG\nEND TYPE\n", "PLY1202", "the type 'B' is not declared")]
  [TestCase("REDIM a%(2)\nq& = VARPTR(a%(0))\nREDIM PRESERVE a%(3)\n", "PLY1201", "REDIM PRESERVE of an array an element of which the program takes the address of")]
  public void Wrong_IsRefused(string program, string code, string message)
    => Refused(program, code, message);

  /// <summary>
  /// A TYPE may point at itself (#4252), a linked list's or a tree's node; PowerBASIC 3.50 PBC.EXE prints this
  /// under DOSBox-X, and refuses a pointer to a TYPE declared later (Error 524, Undefined TYPE), as above.
  /// </summary>
  [Test]
  public void ATypeThatPointsAtItself_WalksAList()
    => Assert.That(Run("TYPE Node\n  v AS INTEGER\n  nx AS Node PTR\nEND TYPE\nDIM a AS Node, b AS Node, p AS Node PTR\na.v = 1 : b.v = 2\na.nx = VARPTR32(b) : b.nx = 0\nPRINT LEN(a); a.v; b.v; (a.nx <> 0); b.nx\np = VARPTR32(a)\nWHILE p <> 0\n  PRINT @p.v;\n  p = @p.nx\nWEND\nPRINT\n"), Is.EqualTo(" 6  1  2 -1  0\n 1  2"));

  [Test]
  public void VariablesInMemory_PastTheirShare_AreRefused() {
    var program = "";
    for (var index = 0; index < 7; ++index)
      program += $"DIM s{index} AS STRING * 32000\nq& = VARPTR(s{index})\n";
    Refused(program, "PLY1201", "variables whose address is taken of more than 192 KB");
  }

}
