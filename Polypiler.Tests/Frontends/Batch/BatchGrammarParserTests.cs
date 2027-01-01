using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Batch;
using Polypiler.Core.Frontends.Batch.Syntax;

namespace Polypiler.Tests.Frontends.Batch;

/// <summary>
/// The entries of <c>batch.pgram</c> (#1644) read exactly what the hand-written forms anchored: the
/// accept set of every command form - keywords in any case, operands in the canonical shapes only - and
/// the raw text the forms captured whole. The goldens (<see cref="BatchProbeTests"/>) pin the same
/// decisions through the frontend; these pin them at the entry, including the near misses that must
/// read as no command at all.
/// </summary>
[TestFixture]
public sealed class BatchGrammarParserTests {

  // ---------------------------------------------------------------------------------------------
  // The preamble and the label line

  [TestCase("setlocal EnableExtensions DisableDelayedExpansion", false)]
  [TestCase("SETLOCAL EnableExtensions EnableDelayedExpansion", true)]
  [TestCase("setlocal\tEnableExtensions\tEnableDelayedExpansion", true)]
  public void Preamble_ReadsTheMode(string text, bool delayed)
    => Assert.That(BatchGrammarParser.TryPreamble(text)!.DelayedExpansion, Is.EqualTo(delayed));

  [TestCase("setlocal")]
  [TestCase("setlocal EnableDelayedExpansion")]
  [TestCase("setlocal EnableExtensions")]
  [TestCase("setlocal EnableExtensions DisableDelayedExpansion x")]
  public void Preamble_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryPreamble(text), Is.Null);

  [TestCase(":main", "main")]
  [TestCase(":eof", "eof")]
  [TestCase(":_a1", "_a1")]
  public void Label_ReadsTheName(string text, string name)
    => Assert.That(BatchGrammarParser.TryLabel(text), Is.EqualTo(name));

  [TestCase(":")]
  [TestCase(":1a")]
  [TestCase(":main x")]
  [TestCase("goto main")]
  public void Label_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryLabel(text), Is.Null);

  // ---------------------------------------------------------------------------------------------
  // SET /A

  [TestCase("set /A \"X=1+1\"", "X", "1+1")]
  [TestCase("SET /a \"x=\"", "x", "")]
  [TestCase("set /a \"X=(1+2)*3\"", "X", "(1+2)*3")]
  [TestCase("set /a \"X=%%I*2\"", "X", "%%I*2")]
  [TestCase("set /a \"X=%A% + 1\"", "X", "%A% + 1")]
  [TestCase("set /A \"X=5\"", "X", "5")]
  public void Stage_SetArith_ReadsTheQuotedAssignment(string text, string destination, string expression) {
    var stage = BatchGrammarParser.TryStage(text, 1, "&&")!;
    Assert.Multiple(() => {
      Assert.That(stage, Is.TypeOf<SetArithStage>());
      Assert.That(((SetArithStage)stage).Destination, Is.EqualTo(destination));
      Assert.That(((SetArithStage)stage).Expression, Is.EqualTo(expression));
      Assert.That(stage.Separator, Is.EqualTo("&&"));
    });
  }

  [TestCase("set /A X=1")]
  [TestCase("set /A \"X=1")]
  [TestCase("set /A \"X=1\" junk")]
  [TestCase("set /A \"X\"")]
  [TestCase("set /A \"X=1\"\"")]
  public void Stage_SetArith_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);

  // ---------------------------------------------------------------------------------------------
  // SET of one operand

  [TestCase("set X=5", "X", "5")]
  [TestCase("SET \"X=%A%\"", "X", "%A%")]
  [TestCase("set x=%errorlevel%", "x", "%errorlevel%")]
  [TestCase("set \"X=%1\"", "X", "%1")]
  [TestCase("set set=1", "set", "1")]
  [TestCase("set X=-5", "X", "-5")]
  [TestCase("set X=0", "X", "0")]
  public void Stage_SetValue_ReadsTheAssignment(string text, string destination, string operand) {
    var stage = BatchGrammarParser.TryStage(text, 1, "&")!;
    Assert.Multiple(() => {
      Assert.That(stage, Is.TypeOf<SetValueStage>());
      Assert.That(((SetValueStage)stage).Destination, Is.EqualTo(destination));
      Assert.That(((SetValueStage)stage).Operand, Is.EqualTo(operand));
      Assert.That(stage.PercentOperands().ToList(), Is.EqualTo(new[] { (0, operand) }));
    });
  }

  [TestCase("set X=05")]
  [TestCase("set X=+5")]
  [TestCase("set X=-0")]
  [TestCase("set X= 5")]
  [TestCase("set X=5 x")]
  [TestCase("set X=")]
  [TestCase("set 5X=1")]
  [TestCase("set X=a.b")]
  [TestCase("set X=%%A")]
  [TestCase("set \"X=05\"")]
  [TestCase("set \"X=1")]
  [TestCase("set \"X\"")]
  [TestCase("set \"X=1\" junk")]
  [TestCase("set")]
  public void Stage_SetValue_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);

  // ---------------------------------------------------------------------------------------------
  // SETLOCAL, ENDLOCAL

  [TestCase("setlocal EnableDelayedExpansion", true)]
  [TestCase("SETLOCAL DISABLEDELAYEDEXPANSION", false)]
  [TestCase("setlocal EnableExtensions EnableDelayedExpansion", true)]
  [TestCase("setlocal EnableExtensions DisableDelayedExpansion", false)]
  public void Stage_SetLocal_ReadsTheMode(string text, bool? delayed)
    => Assert.That(((SetLocalStage)BatchGrammarParser.TryStage(text, 1, "&&")!).DelayedExpansion, Is.EqualTo(delayed));

  [Test]
  public void Stage_SetLocal_BareKeepsTheMode()
    => Assert.That(((SetLocalStage)BatchGrammarParser.TryStage("setlocal", 1, string.Empty)!).DelayedExpansion, Is.Null);

  [TestCase("setlocal EnableExtensions")]
  [TestCase("setlocal Foo")]
  [TestCase("setlocal x EnableDelayedExpansion")]
  public void Stage_SetLocal_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);

  [Test]
  public void Stage_EndLocal_Reads()
    => Assert.That(BatchGrammarParser.TryStage("ENDLOCAL", 1, "&&"), Is.TypeOf<EndLocalStage>());

  [TestCase("endlocal x")]
  [TestCase("endloc")]
  public void Stage_EndLocal_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);

  // ---------------------------------------------------------------------------------------------
  // GOTO and EXIT /B, as stages and as the entries of the flow walk

  [TestCase("goto main", "main")]
  [TestCase("GOTO :eof", ":eof")]
  [TestCase("goto :EOF", ":EOF")]
  [TestCase("goto if", "if")]
  public void Goto_ReadsTheTarget(string text, string target) {
    Assert.Multiple(() => {
      Assert.That(BatchGrammarParser.TryGoto(text)!.Target, Is.EqualTo(target));
      Assert.That(((GotoStage)BatchGrammarParser.TryStage(text, 1, "&&")!).Target, Is.EqualTo(target));
    });
  }

  [TestCase("goto")]
  [TestCase("goto %A%")]
  [TestCase("goto a b")]
  [TestCase("goto 1")]
  public void Goto_RejectsAnythingElse(string text) {
    Assert.Multiple(() => {
      Assert.That(BatchGrammarParser.TryGoto(text), Is.Null);
      Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);
    });
  }

  [TestCase("exit /b", null)]
  [TestCase("EXIT /B 5", "5")]
  [TestCase("exit /B %A%", "%A%")]
  [TestCase("exit /b -3", "-3")]
  [TestCase("exit /b %1", "%1")]
  public void Exit_ReadsTheStatus(string text, string? operand) {
    var stage = BatchGrammarParser.TryExit(text)!;
    Assert.Multiple(() => {
      Assert.That(stage.Operand, Is.EqualTo(operand));
      Assert.That(((ExitStage)BatchGrammarParser.TryStage(text, 1, "&&")!).Operand, Is.EqualTo(operand));
      Assert.That(stage.PercentOperands().ToList(),
        Is.EqualTo(operand is null ? [] : new[] { (0, operand) }));
    });
  }

  [TestCase("exit")]
  [TestCase("exit /b5")]
  [TestCase("exit /b 05")]
  [TestCase("exit /b x")]
  [TestCase("exit /b 5 x")]
  public void Exit_RejectsAnythingElse(string text) {
    Assert.Multiple(() => {
      Assert.That(BatchGrammarParser.TryExit(text), Is.Null);
      Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);
    });
  }

  // ---------------------------------------------------------------------------------------------
  // CALL

  [TestCase("call :main", "main", "")]
  [TestCase("CALL :Main 5 -2", "Main", "5 -2")]
  [TestCase("call :main  5  6", "main", "5  6")]
  [TestCase("call :eof 5", "eof", "5")]
  public void Call_ReadsTheTargetAndTheRawArguments(string text, string target, string arguments) {
    var stage = (CallStage)BatchGrammarParser.TryStage(text, 1, "&&")!;
    Assert.Multiple(() => {
      Assert.That(stage.Target, Is.EqualTo(target));
      Assert.That(stage.Arguments, Is.EqualTo(arguments));
      Assert.That(stage.PercentOperands().ToList(), Is.Empty);
    });
  }

  [TestCase("call main")]
  [TestCase("call")]
  [TestCase("call :1")]
  public void Call_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);

  // The raw arguments still ride the form past the lexer - the quote and the parenthesis read through the
  // span - and the stage builder refuses what it always refused: a percent, then an unbound constant.
  [TestCase("call :main 1%2")]
  [TestCase("call :main (3)")]
  [TestCase("call :main \"A=B\"")]
  public void Call_RefusesArgumentsThatDoNotBind(string text)
    => Assert.That(() => BatchGrammarParser.TryStage(text, 1, "&&"), Throws.TypeOf<BatchFrontend.Refusal>());

  // ---------------------------------------------------------------------------------------------
  // The IF ... GOTO of the flow walk

  [TestCase("if %A% EQU %B% goto done", "%A%", "EQU", "%B%", "done")]
  [TestCase("IF 5 LSS -2 GOTO :eof", "5", "LSS", "-2", ":eof")]
  [TestCase("if %1 geq 3 goto eof", "%1", "geq", "3", "eof")]
  public void IfGoto_ReadsTheComparison(string text, string left, string comparison, string right, string target) {
    var branch = BatchGrammarParser.TryIfGoto(text)!;
    Assert.Multiple(() => {
      Assert.That(branch.Left, Is.EqualTo(left));
      Assert.That(branch.Comparison, Is.EqualTo(comparison));
      Assert.That(branch.Right, Is.EqualTo(right));
      Assert.That(branch.Target, Is.EqualTo(target));
    });
  }

  [TestCase("if A EQU B goto x")]
  [TestCase("if %A% EQUAL 1 goto x")]
  [TestCase("if %A% EQU 5 goto x y")]
  [TestCase("if %A% EQU 5")]
  [TestCase("if %%A EQU 1 goto x")]
  [TestCase("if %A% EQU 05 goto x")]
  public void IfGoto_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryIfGoto(text), Is.Null);

  // ---------------------------------------------------------------------------------------------
  // The FOR /L headers

  [Test]
  public void ForNumeric_ReadsTheSingleLineForm() {
    var header = BatchGrammarParser.TryForNumeric("for /l %%I in (1,1,10) do set /A \"X=%%I\"")!;
    Assert.Multiple(() => {
      Assert.That(header.Iterator, Is.EqualTo('I'));
      Assert.That(header.Start, Is.EqualTo("1"));
      Assert.That(header.Step, Is.EqualTo("1"));
      Assert.That(header.End, Is.EqualTo("10"));
      Assert.That(header.Destination, Is.EqualTo("X"));
      Assert.That(header.Expression, Is.EqualTo("%%I"));
    });
  }

  [Test]
  public void ForNumeric_KeepsTheBoundsRaw() {
    var header = BatchGrammarParser.TryForNumeric("FOR /L %%i IN ( -1 , +0 , 5 ) do set /a \"X=\"")!;
    Assert.Multiple(() => {
      Assert.That(header.Iterator, Is.EqualTo('i'));
      Assert.That(header.Start, Is.EqualTo(" -1 "));
      Assert.That(header.Step, Is.EqualTo(" +0 "));
      Assert.That(header.End, Is.EqualTo(" 5 "));
      Assert.That(header.Expression, Is.EqualTo(""));
    });
  }

  [TestCase("for /l %%I in (1,1,10) do set \"X=1\"")]
  [TestCase("for /l %I in (1,1,10) do set /A \"X=1\"")]
  [TestCase("for /l %%I in (1,1) do set /A \"X=1\"")]
  [TestCase("for /l %%I in (1,1,10 do set /A \"X=1\"")]
  [TestCase("for /l %%I in (1,1,10) do set /A \"X=1")]
  [TestCase("for /l %%I in (,1,10) do set /A \"X=1\"")]
  [TestCase("for /l %%I in (1,1,10) do (set /A \"X=1\"")]
  public void ForNumeric_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryForNumeric(text), Is.Null);

  [TestCase("for /l %%I in (1,1,10) do (set /A \"X=%%I\"", "set /A \"X=%%I\"")]
  [TestCase("for /l %%I in (1,1,10) do ()", ")")]
  [TestCase("for /l %%I in (1,1,10) do (", "")]
  [TestCase("for /l %%I in (1,1,10) do (echo )x", "echo )x")]
  [TestCase("for /l %%I in (1,1,10) do (set \"A=B\")", "set \"A=B\")")]
  public void ForHeader_ReadsTheTailRaw(string text, string tail)
    => Assert.That(BatchGrammarParser.TryForHeader(text)!.Tail, Is.EqualTo(tail));

  [TestCase("for /l %%I in (1,1,10) do echo hi")]
  [TestCase("for /l %%I in (1,1,10) do")]
  [TestCase("for %%I in (1,1,10) do (x")]
  public void ForHeader_RejectsAnythingElse(string text)
    => Assert.That(BatchGrammarParser.TryForHeader(text), Is.Null);

  [Test]
  public void ForHeader_AndForNumeric_DisagreeOnNothingTheirShapesShare()
    => Assert.Multiple(() => {
      Assert.That(BatchGrammarParser.TryForNumeric("for /l %%I in (1,1,10) do (x"), Is.Null);
      Assert.That(BatchGrammarParser.TryForHeader("for /l %%I in (1,1,10) do set /A \"X=1\""), Is.Null);
    });

  // ---------------------------------------------------------------------------------------------
  // Words no form reads, and the stage order

  [TestCase("echo hi")]
  [TestCase("x=")]
  [TestCase("\"x\"")]
  [TestCase("if")]
  [TestCase("set /a \"X=1\" & goto x")]
  [TestCase("rem nothing")]
  public void Stage_NoFormReadsAWordItDoesNotAnchorOn(string text)
    => Assert.That(BatchGrammarParser.TryStage(text, 1, string.Empty), Is.Null);

  [Test]
  public void Stage_CarriesTheSeparatorIntoEveryForm() {
    Assert.Multiple(() => {
      Assert.That(BatchGrammarParser.TryStage("set /A \"X=1\"", 1, "&&")!.Separator, Is.EqualTo("&&"));
      Assert.That(BatchGrammarParser.TryStage("set X=1", 1, "&")!.Separator, Is.EqualTo("&"));
      Assert.That(BatchGrammarParser.TryStage("setlocal", 1, "&&")!.Separator, Is.EqualTo("&&"));
      Assert.That(BatchGrammarParser.TryStage("endlocal", 1, "&")!.Separator, Is.EqualTo("&"));
      Assert.That(BatchGrammarParser.TryStage("goto x", 1, "&&")!.Separator, Is.EqualTo("&&"));
      Assert.That(BatchGrammarParser.TryStage("exit /b", 1, "&")!.Separator, Is.EqualTo("&"));
      Assert.That(BatchGrammarParser.TryStage("call :x", 1, "&&")!.Separator, Is.EqualTo("&&"));
    });
  }

  [Test]
  public void TheLexer_ProducesTheKindsTheFormsAnchorOn() {
    var tokens = BatchStageLexer.Lex("if %A% EQU 5 goto :eof", 7);
    Assert.That(tokens.Select(token => token.Kind).ToList(), Is.EqualTo(new[] {
      BatchTokenKind.Name, BatchTokenKind.Space, BatchTokenKind.Percent, BatchTokenKind.Space,
      BatchTokenKind.Name, BatchTokenKind.Space, BatchTokenKind.Number, BatchTokenKind.Space,
      BatchTokenKind.Name, BatchTokenKind.Space, BatchTokenKind.Label, BatchTokenKind.End,
    }));
    Assert.Multiple(() => {
      Assert.That(tokens[0].Start.Line, Is.EqualTo(7));
      Assert.That(tokens[2].Start.Offset, Is.EqualTo(3));
      Assert.That(tokens[2].End.Offset, Is.EqualTo(6));
    });
  }

  [TestCase("set \"X=1")]
  [TestCase("for /l %%I in (1,1,10) do (x")]
  [TestCase("goto \"x")]
  [TestCase("set /A X=\"5\"")]
  public void TheLexer_NeverFailsOnWhatNoFormReads(string text)
    => Assert.That(BatchStageLexer.Lex(text, 1)[^1].Kind, Is.EqualTo(BatchTokenKind.End));

  [Test]
  public void ExtendedUnifiedForms_ReadAndRejectAsExpected() {
    Assert.Multiple(() => {
      Assert.That(BatchGrammarParser.TryGoto("goto :target")!.Target, Is.EqualTo("target"));
      Assert.That(BatchGrammarParser.TryIfGoto("if \"%~1\"==\"\" goto :__ply_default")!.Comparison, Is.EqualTo("EMPTY_ARG1"));
      Assert.That(BatchGrammarParser.TryIfGoto("if \"!a!\"==\"1\" goto :done")!.Comparison, Is.EqualTo("EQU"));
      Assert.That(BatchGrammarParser.TryIfGoto("if not \"!a!\"==\"1\" goto :done")!.Comparison, Is.EqualTo("NEQ"));
      var assign = BatchGrammarParser.TryIfAssign("if !a! LSS !b! (set \"r=1\") else (set \"r=0\")")!;
      Assert.That((assign.Destination, assign.ThenValue, assign.ElseValue), Is.EqualTo(("r", "1", "0")));
      Assert.That(BatchGrammarParser.TryIfAssign("if !a! LSS !b! (set \"r=1\") else (set \"other=0\")"), Is.Null);
      var trap = BatchGrammarParser.TryIfTrapExit("if \"!_EX!\"==\"1\" (>&2 echo !_MSG! & exit /b 97)")!;
      Assert.That((trap.Left, trap.Right, trap.ExitCode), Is.EqualTo(("!_EX!", "1", "97")));
    });
  }

}
