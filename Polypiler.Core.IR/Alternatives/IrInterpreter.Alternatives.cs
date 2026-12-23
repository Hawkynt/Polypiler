using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>
  /// Whether an alternative (ADR 0400) runs its original part as well, on a copy of the variables, and
  /// fails with <see cref="AlternativeMismatchException"/> when the parts end differently: by value,
  /// trap, how the statements ended or the variables they left. Off, only the chosen part runs. The
  /// test projects turn it on for their whole run. An original part that writes anything but variables,
  /// and a run that is traced, observed or held to a budget, run the chosen part alone.
  /// </summary>
  public static bool CheckAlternatives { get; set; }

  private sealed partial class Machine {

    private object Alternative(IrAlternative alternative, Frame frame) {
      if (!this.ChecksAlternative(IrTree.Nodes(alternative.Original)))
        return this.Evaluate(alternative.Chosen, frame);

      var original = PartOutcome.Of(() => this.Evaluate(alternative.Original, Copy(frame)));
      var chosen = PartOutcome.Of(() => this.Evaluate(alternative.Chosen, frame));
      if (!chosen.Agrees(original))
        throw new AlternativeMismatchException($"the chosen part gives {chosen}, the original part {original}");

      return chosen.Result()!;
    }

    private Flow Alternative(IrAlternativeStmt alternative, Frame frame) {
      if (!this.ChecksAlternative(IrTree.Nodes(alternative.Original)) || !StatementsOf(alternative.Original).All(LocalOnly))
        return this.Run(alternative.Chosen, frame);

      var before = frame.Locals.Keys.ToList();
      var copy = Copy(frame);
      var original = PartOutcome.Of(() => this.Run(alternative.Original, copy));
      var chosen = PartOutcome.Of(() => this.Run(alternative.Chosen, frame));
      if (!chosen.Agrees(original))
        throw new AlternativeMismatchException($"the chosen part ends {chosen}, the original part {original}");

      if (original.Value is Flow.Return && !Equals(frame.Result, copy.Result))
        throw new AlternativeMismatchException($"the chosen part returns {frame.Result ?? "nothing"}, the original part {copy.Result ?? "nothing"}");

      // A variable the parts leave different is a mismatch only once the code after them reads it: the rule's proof is of what stays live.
      foreach (var local in before.Where(local => !Equals(frame.Locals[local].Value, copy.Locals[local].Value)))
        (frame.Disputed ??= [])[local] = $"the chosen part leaves '{local.Name}' {frame.Locals[local].Value}, the original part {copy.Locals[local].Value}, and it is read after them";

      return (Flow)chosen.Result()!;
    }

    /// <summary>Whether both parts of an alternative run: in check mode, for an original part that writes nothing but variables, outside a traced, observed or budgeted run.</summary>
    private bool ChecksAlternative(IEnumerable<IrExpr> original)
      => CheckAlternatives && this.Session is null && this.Observer is null && !this._budgeted
        && original.All(node => IrPurity.IsSideEffectFreeNode(node) || node is IrStep { Target: IrLocalRef });

    private static IEnumerable<IrStmt> StatementsOf(IrStmt statement)
      => [statement, .. (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).SelectMany(StatementsOf)];

    /// <summary>A statement that writes nothing but variables of the function itself.</summary>
    private static bool LocalOnly(IrStmt statement) => statement is IrBlock or IrDeclare { Local.IsReference: false } or IrAssign { Local.IsReference: false } or IrExprStmt
      or IrIf or IrWhile or IrDoWhile or IrFor or IrBreak or IrContinue or IrReturn;

    /// <summary>The variables of a frame, each in a cell of its own that starts with the same value.</summary>
    private static Frame Copy(Frame frame) {
      var copy = new Frame { Cursor = frame.Cursor, Result = frame.Result, Disputed = frame.Disputed is null ? null : new(frame.Disputed) };
      foreach (var (local, cell) in frame.Locals)
        copy.Locals[local] = new Cell(cell.Value);

      return copy;
    }

  }

  /// <summary>How one part of an alternative ended: with a value, or with an exception.</summary>
  private sealed record PartOutcome(object? Value, Exception? Thrown) {

    public static PartOutcome Of(Func<object?> run) {
      try {
        return new(run(), null);
      } catch (Exception exception) when (exception is IrException or InvalidOperationException and not AlternativeMismatchException) {
        return new(null, exception);
      }
    }

    public bool Agrees(PartOutcome other) => this.Thrown is null
      ? other.Thrown is null && Equals(this.Value, other.Value)
      : other.Thrown is not null && this.Thrown.GetType() == other.Thrown.GetType() && this.Thrown.Message == other.Thrown.Message;

    /// <summary>The value, or the exception thrown again.</summary>
    public object? Result() {
      if (this.Thrown is not null)
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(this.Thrown);

      return this.Value;
    }

    public override string ToString() => this.Thrown is null ? $"{this.Value ?? "nothing"}" : $"{this.Thrown.GetType().Name}: {this.Thrown.Message}";

  }

}

/// <summary>The parts of an alternative ended differently under <see cref="IrInterpreter.CheckAlternatives"/>: the rule that made it was wrong.</summary>
public sealed class AlternativeMismatchException : InvalidOperationException {

  /// <summary>Creates the exception.</summary>
  /// <param name="message">How the parts differ.</param>
  public AlternativeMismatchException(string message) : base($"The parts of an alternative differ: {message}.") { }

}
