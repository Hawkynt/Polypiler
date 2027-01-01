using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>The entry point of the PowerBASIC frontend (#2348): its arguments, its options, the names it gives and its metastatements.</summary>
[TestFixture]
public sealed class PowerBasicFrontendTests {

  [Test]
  public void Import_WithoutAFileName_Throws()
    => Assert.That(() => PowerBasicFrontend.Import(null!, ""), Throws.ArgumentNullException);

  [Test]
  public void Import_WithoutASource_Throws()
    => Assert.That(() => PowerBasicFrontend.Import("T.BAS", null!), Throws.ArgumentNullException);

  [Test]
  public void Import_WithTheDefaultOptions_FindsNoIncludeFile() {
    var result = PowerBasicFrontend.Import("T.BAS", "$INCLUDE \"A.BI\"\n");
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("PLY1203"));
    Assert.That(PowerBasicImportOptions.Default.Include, Is.Null);
  }

  [Test]
  public void Import_AnEmptyProgram_GivesAMainThatDoesNothing()
    => Assert.That(PowerBasicRun.Output("T.BAS", ""), Is.Empty);

  [TestCase("pb35")]
  [TestCase("pb36")]
  public void Dialect_ReadsTheSameLanguage(string dialect)
    => Assert.That(PowerBasicFrontend.Import("T.BAS", "PRINT 1\n", new() { Dialect = dialect }).Diagnostics, Is.Empty);

  [Test]
  public void Dialect_ThatIsUnknown_Throws()
    => Assert.That(() => PowerBasicFrontend.Import("T.BAS", "", new() { Dialect = "pb99" }), Throws.ArgumentException.With.Message.Contains("unknown PowerBASIC dialect 'pb99'"));

  [TestCase("HELLO.BAS", "HELLO")]
  [TestCase("my-prog.bas", "myprog")]
  [TestCase("1st.bas", "Program1st")]
  [TestCase("---.bas", "Program")]
  [TestCase("PATH/TO/X.BAS", "X")]
  public void Module_IsNamedAfterTheFile(string file, string name)
    => Assert.That(PowerBasicRun.Module(file, "PRINT 1\n").Name, Is.EqualTo(name));

  [Test]
  public void Include_ReadsTheFileByTheNameItGives_AndItsOwnIncludes() {
    var files = new Dictionary<string, string> {
      ["A.BI"] = "$INCLUDE \"B.BI\" ' the next\nSUB A\nPRINT \"a\"; B$\nEND SUB\n",
      ["B.BI"] = "FUNCTION B$\nB$ = \"b\"\nEND FUNCTION\n"
    };
    Assert.That(PowerBasicRun.Output("T.BAS", "$INCLUDE \"A.BI\"\nCALL A\n", name => files.GetValueOrDefault(name)), Is.EqualTo("ab\n"));
  }

  [Test]
  public void Include_WithoutQuotes_NamesTheFile()
    => Assert.That(PowerBasicRun.Output("T.BAS", "$INCLUDE A.BI\n", name => name == "A.BI" ? "PRINT 1\n" : null), Is.EqualTo(" 1 \n"));

  [Test]
  public void Include_InASkippedBranch_IsNotRead()
    => Assert.That(PowerBasicRun.Output("T.BAS", "$IF 0\n$INCLUDE \"NONE.BI\"\n$ENDIF\nPRINT 1\n"), Is.EqualTo(" 1 \n"));

  [Test]
  public void Include_OfItself_StopsAtTheDepthLimit() {
    var diagnostics = PowerBasicRun.Refused("$INCLUDE \"SELF.BI\"\n", name => "$INCLUDE \"SELF.BI\"\n");
    Assert.That(diagnostics.Single().Message, Does.Contain("nests deeper than 16 files"));
  }

  [Test]
  public void Include_ThatIsMissing_NamesTheFileAndTheLine() {
    var diagnostic = PowerBasicRun.Refused("PRINT 1\n$INCLUDE \"GONE.BI\"\n").Single();
    Assert.That((diagnostic.Code, diagnostic.Line), Is.EqualTo(("PLY1203", 2)));
    Assert.That(diagnostic.Message, Does.Contain("GONE.BI"));
  }

  [TestCase("$LINK \"M.PBU\"\n")]
  [TestCase("$LINK \"m.pbu\"\n")]
  [TestCase("$LINK M.PBU ' the unit\n")]
  public void Link_OfAUnit_ReadsItsSourceBesideIt(string line) {
    const string unit = "$COMPILE UNIT\nFUNCTION Twice%(BYVAL a%)\nTwice% = a% * 2\nEND FUNCTION\nSUB Bump(x%)\nx% = x% + 1\nEND SUB\n";
    var program = line + "DECLARE FUNCTION Twice%(BYVAL a%)\nDECLARE SUB Bump(x%)\nn% = Twice%(4)\nCALL Bump(n%)\nPRINT n%\n";
    Assert.That(PowerBasicRun.Output("T.BAS", program, name => name.ToUpperInvariant() == "M.BAS" ? unit : null), Is.EqualTo(" 9 \n"));
  }

  [TestCase("$LINK \"GONE.PBU\"\n")]
  [TestCase("$LINK \"ASM.OBJ\"\n")]
  public void Link_OfAnObjectFileOrAUnitWithoutItsSource_IsRefused(string line) {
    var diagnostic = PowerBasicRun.Refused(line, name => name == "ASM.BAS" ? "PRINT 1\n" : null).Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY1201", "PowerBASIC construct '$LINK of an object file, or of a unit whose source is not beside it' is not supported")));
  }

  [Test]
  public void Link_OfItself_StopsAtTheDepthLimit() {
    var diagnostics = PowerBasicRun.Refused("$LINK \"SELF.PBU\"\n", name => "$LINK \"SELF.PBU\"\n");
    Assert.That(diagnostics.Single().Message, Does.Contain("$LINK \"SELF.PBU\" nests deeper than 16 files"));
  }

  [TestCase("1 AND 3", true)]
  [TestCase("1 AND 2", false)]
  [TestCase("0 OR 4", true)]
  [TestCase("5 XOR 5", false)]
  [TestCase("1 = 1", true)]
  [TestCase("1 <> 1", false)]
  [TestCase("1 <= 0", false)]
  [TestCase("1 >= 0", true)]
  [TestCase("1 < 2", true)]
  [TestCase("1 > 2", false)]
  [TestCase("1 + 1 - 2", false)]
  [TestCase("2 * 3 \\ 2 MOD 2", true)]
  [TestCase("-(1) + +2", true)]
  [TestCase("NOT -1", false)]
  [TestCase("%TWO = 2", true)]
  public void Conditional_EvaluatesItsExpressionOfEquates(string condition, bool taken)
    => Assert.That(PowerBasicRun.Output("T.BAS", $"%TWO = 2\n$IF {condition} ' a note\nPRINT 1\n$ENDIF\n"), Is.EqualTo(taken ? " 1 \n" : ""));

  [Test]
  public void Program_WithADeepExpression_Imports() {
    var deep = new string('(', 400) + "1" + new string(')', 400);
    Assert.That(PowerBasicRun.Run($"PRINT {deep}"), Is.EqualTo(" 1 \n"));
  }

}
