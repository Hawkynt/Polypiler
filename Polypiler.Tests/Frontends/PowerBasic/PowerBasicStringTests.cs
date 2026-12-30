using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The string, environment and directory functions (#2405) on the IR interpreter. <c>TALLY</c>,
/// <c>EXTRACT$</c>, <c>REMOVE$</c>, <c>INSTR ANY</c>, <c>VERIFY</c>, <c>REPLACE</c>, <c>TRIM$</c>, <c>CHR$</c>
/// of a list, <c>ASC</c>, <c>LSET</c>, <c>RSET</c>, <c>DIR$</c> and <c>MKDIR</c> are checked against
/// PB-Compiler's x64 build by <c>tests/fixtures/powerbasic/strings/STRINGS.BAS</c>; these cases give the host
/// an environment and directories, and hold the forms that build has not.
/// </summary>
[TestFixture]
public sealed class PowerBasicStringTests {

  private static (string Output, int? Status) Run(string program, FixedHost? host = null) {
    var module = PowerBasicRun.Module("T.BAS", program);
    host ??= new FixedHost([], new Dictionary<string, string>());
    int? status = null;
    try {
      IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    } catch (IrExitException exit) {
      status = exit.Status;
    }

    return (PowerBasicRun.Normalized(host.Output), status);
  }

  [Test]
  public void Environ_IsTheHostsVariable() {
    var host = new FixedHost([], new Dictionary<string, string> { ["PBVAR"] = "value" });
    Assert.That(Run("PRINT \"[\"; ENVIRON$(\"PBVAR\"); \"][\"; ENVIRON$(\"NONE\"); \"]\"\n", host).Output, Is.EqualTo("[value][]"));
  }

  [Test]
  public void RemoveAny_TakesOutTheCharactersOfTheSet()
    => Assert.That(Run("PRINT REMOVE$(\"the cat\", ANY \"ta\"); \"|\"; REMOVE$(\"abc\", ANY \"\")\n").Output, Is.EqualTo("he c|abc"));

  [Test]
  public void AscOfAPosition_IsTheCodeThere()
    => Assert.That(Run("PRINT ASC(\"abc\", 0); ASC(\"abc\", 4); ASC(\"\", 1); ASC(\"abc\", 2); ASC(\"abc\", -1)\n").Output, Is.EqualTo(" 97  0  0  98  97"));

  [Test]
  public void Statements_ChangeAParameterOfTheCaller() {
    const string program = "SUB S(t AS STRING)\nLSET t = \"xa\"\nREPLACE \"a\" WITH \"b\" IN t\nASC(t, 3) = 67\nEND SUB\nv$ = \"aaaa\"\nS v$\nPRINT v$; \"|\"\n";
    Assert.That(Run(program).Output, Is.EqualTo("xbC |"));
  }

  [Test]
  public void Dir_WithoutASearch_IsEmpty()
    => Assert.That(Run("PRINT \"[\"; DIR$; \"]\"\n").Output, Is.EqualTo("[]"));

  [Test]
  public void Dir_WithAConstantAttribute_SearchesTheFiles() {
    var host = new FixedHost([], new Dictionary<string, string>());
    host.Open("A.TXT", IrHostMode.Write).Close();
    Assert.That(Run("PRINT DIR$(\"*.TXT\", 0); \"|\"; DIR$(\"\")\n", host).Output, Is.EqualTo("A.TXT|"));
  }

  [Test]
  public void Chdir_MakesRelativePathsItsOwn() {
    const string program = "MKDIR \"SUB\"\nCHDIR \"SUB\"\nOPEN \"IN.TXT\" FOR OUTPUT AS #1\nPRINT #1, \"x\"\nCLOSE\nPRINT DIR$(\"*.*\")\n";
    var host = new FixedHost([], new Dictionary<string, string>());
    Assert.That(Run(program, host).Output, Is.EqualTo("IN.TXT"));
    Assert.That(host.Files.Keys, Has.Member("SUB/IN.TXT"));
  }

  [TestCase("CHDIR \"NOWHERE\"\n", "Error 76")]
  [TestCase("RMDIR \"NOWHERE\"\n", "Error 76")]
  [TestCase("MKDIR \"D\"\nOPEN \"D\\F\" FOR OUTPUT AS #1\nCLOSE\nRMDIR \"D\"\n", "Error 75")]
  [TestCase("MKDIR \"NO\\D\"\n", "Error 76")]
  [TestCase("ON ERROR RESUME NEXT\nRMDIR \"X\"\nPRINT ERR\n", " 76")]
  public void Directories_FailAsPowerBasicNumbersIt(string program, string expected) {
    var (output, _) = Run(program);
    Assert.That(output, Does.StartWith(expected));
  }

  private static readonly object[] _refusals = [
    new object[] { "PRINT TALLY(1, \"a\")\n", "PLY1202", "type mismatch: TALLY takes a string" },
    new object[] { "PRINT TALLY(\"a\")\n", "PLY1202", "TALLY takes 2 argument(s), not 1" },
    new object[] { "PRINT VERIFY(\"a\")\n", "PLY1202", "VERIFY takes 2 or 3 argument(s), not 1" },
    new object[] { "PRINT TRIM$(\"a\", \"b\")\n", "PLY1202", "TRIM$ takes 1 argument(s), not 2" },
    new object[] { "PRINT ENVIRON$(1)\n", "PLY1201", "ENVIRON$ of a number" },
    new object[] { "PRINT DIR$(\"*\", a)\n", "PLY1201", "DIR$ with an attribute that is no constant" },
    new object[] { "PRINT DIR$(\"*\", 0, 1)\n", "PLY1202", "DIR$ takes 0 or 1 or 2 argument(s), not 3" },
    new object[] { "PRINT ASC(\"a\", 1, 2)\n", "PLY1202", "ASC takes 1 or 2 argument(s), not 3" },
    new object[] { "PRINT CHR$()\n", "PLY1202", "CHR$ takes 1 argument(s), not 0" },
    new object[] { "x = ANY \"a\" + 1\n", "PLY1200", "" },
    new object[] { "PRINT LEN(ANY \"a\")\n", "PLY1202", "ANY stands only in INSTR, TALLY, EXTRACT$ and REMOVE$" },
    new object[] { "b$ = \"a\"\nREPLACE ANY \"a\" WITH \"b\" IN b$\n", "PLY1201", "REPLACE ANY" },
    new object[] { "REPLACE \"a\" WITH \"b\" IN n%\n", "PLY1202", "type mismatch: REPLACE changes a string, not a INTEGER" },
    new object[] { "LSET n% = \"a\"\n", "PLY1202", "type mismatch: LSET changes a string" },
    new object[] { "RSET n% = \"a\"\n", "PLY1202", "type mismatch: RSET changes a string" },
    new object[] { "ASC(n%, 1) = 65\n", "PLY1202", "type mismatch: ASC changes a string" },
    new object[] { "MKDIR 1\n", "PLY1202", "type mismatch: a string is expected" },
  ];

  [TestCaseSource(nameof(_refusals))]
  public void Program_IsRefused(string program, string code, string message) {
    var diagnostics = PowerBasicRun.Refused(program);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), () => string.Join("\n", diagnostics));
    Assert.That(diagnostics.Any(diagnostic => diagnostic.Message.Contains(message, System.StringComparison.Ordinal)), () => string.Join("\n", diagnostics));
  }

}
