using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>STATIC</c> dynamic arrays of a procedure and shared dynamic arrays of the main program (#2356) on
/// the IR interpreter. <c>tests/fixtures/powerbasic/arrays/SHARRAY.BAS</c> checks them against
/// PB-Compiler's x64 build; these cases hold the kinds of element, the ranks and the passing.
/// </summary>
[TestFixture]
public sealed class PowerBasicGlobalArrayTests {

  private static string Run(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  [Test]
  public void SharedArray_ResizedInAProcedure_IsResizedForTheMainProgram() {
    const string program = "REDIM g%(1)\ng%(1) = 4\nGrow\nPRINT UBOUND(g%); g%(1); g%(3)\n"
      + "SUB Grow\nSHARED g%()\nREDIM PRESERVE g%(3)\ng%(3) = 9\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 3  4  9"));
  }

  [Test]
  public void SharedArray_DeclaredByDimShared_TakesARedim() {
    const string program = "DIM SHARED a()\nREDIM a(3)\na(3) = 5\nShow\nSUB Show\nPRINT UBOUND(a); a(3)\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 3  5"));
  }

  [Test]
  public void SharedArray_ReadByAFunction_SeesTheLastRedim() {
    const string program = "DIM SHARED v&()\nREDIM v&(2 TO 4)\nv&(4) = 40\nPRINT Top&\nREDIM v&(2 TO 6)\nPRINT Top&\n"
      + "FUNCTION Top&\nTop& = UBOUND(v&) * 100 + v&(4)\nEND FUNCTION\n";
    Assert.That(Run(program), Is.EqualTo(" 440\n 600"));
  }

  [Test]
  public void StaticArray_KeepsItsElementsAndBoundsBetweenCalls() {
    const string program = "FOR i% = 1 TO 3 : Tally i% : NEXT\n"
      + "SUB Tally (n%)\nSTATIC t&(), calls%\ncalls% = calls% + 1\nREDIM PRESERVE t&(1 TO calls%)\nt&(calls%) = n% * n%\nPRINT UBOUND(t&); t&(1); t&(calls%)\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 1  1  1\n 2  1  4\n 3  1  9"));
  }

  [Test]
  public void StaticArray_StartsWithoutElements() {
    const string program = "Once\nOnce\nSUB Once\nSTATIC w$()\nIF UBOUND(w$) < 0 THEN REDIM w$(2) : w$(0) = \"first\" ELSE w$(0) = w$(0) + \"+\"\nPRINT w$(0); UBOUND(w$)\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo("first 2\nfirst+ 2"));
  }

  [Test]
  public void StaticArrays_OfTwoProcedures_AreTheirOwn() {
    const string program = "A\nB\nA\nSUB A\nSTATIC x%()\nREDIM PRESERVE x%(UBOUND(x%) + 1)\nPRINT \"A\"; UBOUND(x%)\nEND SUB\n"
      + "SUB B\nSTATIC x%()\nREDIM x%(7)\nPRINT \"B\"; UBOUND(x%)\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo("A 0\nB 7\nA 1"));
  }

  [Test]
  public void SharedArray_OfTwoDimensions_IsResizedInAProcedure() {
    const string program = "DIM SHARED m%(0, 0)\nFill\nPRINT UBOUND(m%, 1); UBOUND(m%, 2); m%(2, 3)\n"
      + "SUB Fill\nREDIM m%(1 TO 2, 1 TO 3)\nm%(2, 3) = 23\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 2  3  23"));
  }

  [Test]
  public void SharedArray_OfRecords_HoldsEachField() {
    const string program = "TYPE P\nx AS INTEGER\nn AS STRING * 3\nEND TYPE\nDIM SHARED q(0) AS P\nMake\nPRINT UBOUND(q); q(2).x; q(2).n\n"
      + "SUB Make\nREDIM q(2) AS P\nq(2).x = 7\nq(2).n = \"abc\"\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 2  7 abc"));
  }

  [Test]
  public void SharedArray_RedimmedEmpty_HasAnUpperBoundBelowItsLowerOne() {
    const string program = "DIM SHARED e%()\nREDIM e%(1 TO 0)\nPRINT LBOUND(e%); UBOUND(e%)\n";
    Assert.That(Run(program), Is.EqualTo(" 1  0"));
  }

  [Test]
  public void SharedArray_ErasedAndRedimmed_HasNewElements() {
    const string program = "DIM SHARED g%()\nREDIM g%(3)\ng%(1) = 5\nERASE g%\nREDIM g%(2)\nPRINT UBOUND(g%); g%(1)\n";
    Assert.That(Run(program), Is.EqualTo(" 2  0"));
  }

  [Test]
  public void SharedArray_PassedToAProcedureThatResizesIt_IsResized() {
    const string program = "REDIM g&(1 TO 2)\ng&(1) = 7\nWiden g&()\nPRINT UBOUND(g&); g&(1); g&(5)\nShow\n"
      + "SUB Widen (a() AS LONG)\nREDIM PRESERVE a(1 TO 5)\na(5) = 55\nEND SUB\n"
      + "SUB Show\nSHARED g&()\nPRINT UBOUND(g&); g&(5)\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 5  7  55\n 5  55"));
  }

  [Test]
  public void StaticArray_PassedToAProcedureThatResizesIt_KeepsTheNewSize() {
    const string program = "Keep\nKeep\nSUB Widen (a() AS LONG)\nREDIM PRESERVE a(1 TO 5)\na(5) = 55\nEND SUB\n"
      + "SUB Keep\nSTATIC k() AS LONG\nWiden k()\nk(1) = k(1) + 1\nPRINT UBOUND(k); k(1); k(5)\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 5  1  55\n 5  2  55"));
  }

  [Test]
  public void SharedArray_OfConstantBounds_PassedByAProcedureToOneThatResizesIt_IsResized() {
    const string program = "SUB S (a())\nREDIM a(2)\na(2) = 6\nEND SUB\nSUB P\nS g()\nEND SUB\nDIM SHARED g(3)\nP\nPRINT UBOUND(g); g(2)\n";
    Assert.That(Run(program), Is.EqualTo(" 2  6"));
  }

  [Test]
  public void SharedArray_OfAName_AProcedureDeclaresItself_StaysTheMainPrograms() {
    const string program = "DIM SHARED g%(1)\ng%(1) = 4\nOwn\nPRINT UBOUND(g%); g%(1)\n"
      + "SUB Own\nDIM g%(2)\nREDIM g%(5)\ng%(1) = 9\nPRINT UBOUND(g%);\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 5  1  4"));
  }

  [Test]
  public void MainArray_RedimmedInADefFn_IsTheFunctionsOwn() {
    // PB-Compiler's build prints " 6  1": the REDIM of a DEF FN makes an array of its own.
    const string program = "REDIM d%(1)\nDEF FNgrow%\nREDIM d%(6)\nd%(6) = 3\nFNgrow% = UBOUND(d%)\nEND DEF\nx% = FNgrow%\nPRINT x%; UBOUND(d%)\n";
    Assert.That(Run(program), Is.EqualTo(" 6  1"));
  }

  [TestCase("DIM SHARED v(0) AS LONG", " 3  8")]
  [TestCase("DIM SHARED v(0)", " 3  8")]
  public void SharedArray_RedimmedByItsNameAlone_IsTheMainPrograms(string declaration, string expected)
    => Assert.That(Run(declaration + "\nGrow\nPRINT UBOUND(v); v(3)\nSUB Grow\nREDIM v(3)\nv(3) = 8\nEND SUB\n"), Is.EqualTo(expected));

  [Test]
  public void SharedArray_OfConstantBounds_StaysAnArrayGlobal() {
    var module = PowerBasicRun.Module("T.BAS", "DIM SHARED f%(3)\nf%(3) = 1\nPRINT f%(3)\n");
    Assert.That(module.Globals.Single(global => global.Name == "f").Type, Is.EqualTo(IrType.Array(IrType.I16)));
  }

  [Test]
  public void SharedArray_Dynamic_IsAFieldOfTheModulesObject() {
    var module = PowerBasicRun.Module("T.BAS", "DIM SHARED d%()\nREDIM d%(3)\n");
    var type = (IrClassType)module.Types.Single();
    Assert.That(type.Fields.Single().Type, Is.EqualTo(IrType.Array(IrType.I16)));
    Assert.That(module.Globals.Single(global => global.Type.IsObject).Initializer, Is.Null);
  }

  [Test]
  public void Program_WithoutGlobalDynamicArrays_DeclaresNoType()
    => Assert.That(PowerBasicRun.Module("T.BAS", "REDIM d%(3)\nPRINT UBOUND(d%)\n").Types, Is.Empty);

}
