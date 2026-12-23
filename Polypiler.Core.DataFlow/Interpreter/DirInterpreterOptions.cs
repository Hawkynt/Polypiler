using System;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;

namespace Polypiler.Core.DataFlow;

/// <summary>How <see cref="DirInterpreter"/> runs a function.</summary>
public sealed record DirInterpreterOptions {

  /// <summary>The options of a run with the default budget and no host.</summary>
  public static DirInterpreterOptions Default { get; } = new();

  /// <summary>
  /// The most steps the run may take: each instruction executed is one, and so is each terminator. The
  /// default is that of <see cref="InterpreterOptions.MaxSteps"/>.
  /// </summary>
  /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
  public long MaxSteps {
    get;
    init {
      ArgumentOutOfRangeException.ThrowIfNegative(value);
      field = value;
    }
  } = InterpreterOptions.DefaultMaxSteps;

  /// <summary>The host of the host operations, as <see cref="IrInterpreter"/> uses it; <see langword="null"/> when the function uses none.</summary>
  public IIrHost? Host { get; init; }

}
