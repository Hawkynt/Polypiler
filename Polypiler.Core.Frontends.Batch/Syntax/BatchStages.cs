using System.Collections.Generic;

namespace Polypiler.Core.Frontends.Batch.Syntax;

/// <summary>
/// One command of a chain, as <c>batch.pgram</c> reads it: the shape the phase expands. The chain
/// separator is known only where the chain was split, so the phase supplies it to the parser and every
/// form carries it. Operands are held as their raw token text: the percent expansion of the physical
/// line and the constant evaluation are the phase's, not the parser's.
/// </summary>
internal abstract record ParsedStage(string Separator) {

  /// <summary>The operand slots a percent expansion pre-expands before any command of the line runs.</summary>
  public virtual IEnumerable<(int Slot, string Token)> PercentOperands() => [];

}

/// <summary>A <c>SET /A</c> assignment.</summary>
internal sealed record SetArithStage(string Separator, string Destination, string Expression) : ParsedStage(Separator);

/// <summary>A <c>SET</c> assignment of one operand.</summary>
internal sealed record SetValueStage(string Separator, string Destination, string Operand) : ParsedStage(Separator) {

  public override IEnumerable<(int Slot, string Token)> PercentOperands() {
    if (this.Operand.Length > 0 && this.Operand[0] != '!')
      yield return (0, this.Operand);
  }

}

/// <summary>A <c>SETLOCAL</c>, with the delayed-expansion mode it states, if any.</summary>
internal sealed record SetLocalStage(string Separator, bool? DelayedExpansion) : ParsedStage(Separator);

/// <summary>An <c>ENDLOCAL</c>.</summary>
internal sealed record EndLocalStage(string Separator) : ParsedStage(Separator);

/// <summary>A <c>GOTO</c>.</summary>
internal sealed record GotoStage(string Separator, string Target) : ParsedStage(Separator);

/// <summary>An <c>EXIT /B</c>, with the status operand it states, if any.</summary>
internal sealed record ExitStage(string Separator, string? Operand) : ParsedStage(Separator) {

  public override IEnumerable<(int Slot, string Token)> PercentOperands() {
    if (this.Operand is { Length: > 0 } operand && operand[0] != '!')
      yield return (0, operand);
  }

}

/// <summary>
/// A <c>CALL :label</c> with its arguments: the text between the label and the end, exactly as the
/// chain's command holds it, because the argument of a CALL is any run the hand-written form captured,
/// and with the positional values the action binds from it - a dynamic argument names itself in its
/// own refusal there, before any command of the line runs, as it did in the stage the form built.
/// </summary>
internal sealed record CallStage(string Separator, string Target, string Arguments, int[] Values) : ParsedStage(Separator);

/// <summary>The preamble line, with the delayed-expansion mode it names.</summary>
/// <param name="DelayedExpansion">Whether the preamble enables delayed expansion.</param>
internal sealed record PreambleResult(bool DelayedExpansion);

/// <summary>An <c>IF ... GOTO</c>, with its operands, comparison and target as written.</summary>
/// <param name="Left">The left operand.</param>
/// <param name="Comparison">The comparison mnemonic.</param>
/// <param name="Right">The right operand.</param>
/// <param name="Target">The jump target.</param>
internal sealed record IfGotoResult(string Left, string Comparison, string Right, string Target);

/// <summary>An <c>IF ... (set "D=V1") else (set "D=V2")</c> conditional assignment.</summary>
internal sealed record IfAssignResult(string Left, string Comparison, string Right, string Destination, string ThenValue, string ElseValue);

/// <summary>An <c>IF "L"=="R" (&gt;&amp;2 echo !MSG! &amp; exit /b CODE)</c> guarded trap exit.</summary>
internal sealed record IfTrapExitResult(string Left, string Right, string ExitCode);

/// <summary>The bounds of a <c>FOR /L</c>, raw as written: the phase trims, refuses the dynamic ones and evaluates.</summary>
/// <param name="Iterator">The iterator letter.</param>
/// <param name="Start">The start bound.</param>
/// <param name="Step">The step bound.</param>
/// <param name="End">The end bound.</param>
internal abstract record ForBounds(char Iterator, string Start, string Step, string End);

/// <summary>A single-line <c>FOR /L</c> whose body is one <c>SET /A</c> assignment.</summary>
/// <param name="Destination">The assignment's destination.</param>
/// <param name="Expression">The assignment's expression, empty when it holds none.</param>
internal sealed record ForNumericResult(char Iterator, string Start, string Step, string End, string Destination, string Expression)
  : ForBounds(Iterator, Start, Step, End);

/// <summary>The header of a compound <c>FOR /L</c>, with the tail of its body as it opens the line.</summary>
/// <param name="Tail">Everything from the parenthesis to the end of the line.</param>
internal sealed record ForHeaderResult(char Iterator, string Start, string Step, string End, string Tail)
  : ForBounds(Iterator, Start, Step, End);
