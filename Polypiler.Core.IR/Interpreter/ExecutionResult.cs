using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Core.IR.Interpreter;

/// <summary>How a run ended.</summary>
public enum Outcome {

  /// <summary>The function returned, with <see cref="ExecutionResult.Value"/> or, for a <c>void</c> function, without one.</summary>
  Returned,

  /// <summary>A trap or a throw left the function: <see cref="ExecutionResult.Trap"/> names the trap, <see cref="ExecutionResult.Thrown"/> the class of the object thrown.</summary>
  Trapped,

  /// <summary>The run was ended with a diagnostic (<see cref="ExecutionResult.Diagnostics"/>): a budget, an unmodelled external, an argument that does not fit, a module that does not verify.</summary>
  Aborted,

  /// <summary>An operation's contract left the behaviour undefined (#122): the run has no value and no trap from there on.</summary>
  UndefinedBehaviourReached

}

/// <summary>Where a run was when it ended: the function and the statement executing.</summary>
/// <param name="Function">The name of the function; <c>&lt;lambda&gt;</c> for the body of a lambda.</param>
/// <param name="Statement">The statement, the very node of the function.</param>
public sealed record ExecutionPoint(string Function, IrStmt Statement);

/// <summary>What <see cref="IrInterpreter.Run"/> observed of a run (#119).</summary>
public sealed record ExecutionResult {

  /// <summary>How the run ended.</summary>
  public required Outcome Outcome { get; init; }

  /// <summary>The value returned; <see langword="null"/> for a <c>void</c> function and for every other outcome.</summary>
  public IrValue? Value { get; init; }

  /// <summary>The trap that left the function, or <see langword="null"/>; also <see langword="null"/> for an object the program threw itself.</summary>
  public IrTrap? Trap { get; init; }

  /// <summary>The class of the object that left the function, a trap's class included; <see langword="null"/> for every other outcome.</summary>
  public IrClassType? Thrown { get; init; }

  /// <summary>Where a trap, an abort during execution or the undefined behaviour happened; <see langword="null"/> otherwise.</summary>
  public ExecutionPoint? At { get; init; }

  /// <summary>The observable effects, in the order they happened, up to the end of the run.</summary>
  public ImmutableArray<EffectEvent> Trace { get; init; } = [];

  /// <summary>The steps taken: each statement executed, each call and each pass of a loop.</summary>
  public long Steps { get; init; }

  /// <summary>
  /// The allocations made: one per executed array creation, object creation, collection creation and closure.
  /// </summary>
  public long Allocations { get; init; }

  /// <summary>The deepest the run nested frames: 1 for a function that calls nothing, 0 when nothing ran.</summary>
  public int MaxFrameDepth { get; init; }

  /// <summary>
  /// With <see cref="InterpreterOptions.RecordValues"/>, every scalar value each variable was given, in order,
  /// the parameters' arguments first; keyed by the very variable of the function. <see langword="null"/> without.
  /// </summary>
  public ImmutableDictionary<IrLocal, ImmutableArray<IrValue>>? RecordedValues { get; init; }

  /// <summary>Why an <see cref="Outcome.Aborted"/> run was ended, the reason first; empty for every other outcome.</summary>
  public ImmutableArray<Diagnostic> Diagnostics { get; init; } = [];

  /// <summary>The reason of an aborted run, or <see langword="null"/>.</summary>
  public Diagnostic? Diagnostic => this.Diagnostics.FirstOrDefault();

}
