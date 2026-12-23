using System;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Optimize;

/// <summary>
/// The work a stage of the optimizer may spend on one function, in work units that count what the
/// stage looked at, never the time it took (#157): the same module gives the same result on any machine.
/// </summary>
/// <param name="UnitsPerInstruction">The units for each statement and expression node of the function when the stage starts.</param>
/// <param name="BaseUnits">The units every function has besides.</param>
public sealed record OptimizationBudget(int UnitsPerInstruction, long BaseUnits) {

  /// <summary>The budget of <c>translate</c>: 64 units an instruction and 10 000 besides.</summary>
  public static OptimizationBudget Default { get; } = new(64, 10_000);

  /// <summary>The units a function may spend in one stage.</summary>
  /// <param name="function">The function, as the stage found it.</param>
  /// <returns><see cref="UnitsPerInstruction"/> times its statements and expression nodes, plus <see cref="BaseUnits"/>.</returns>
  public long For(IrFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return (long)this.UnitsPerInstruction * IrPassSupport.Size(function.Body) + this.BaseUnits;
  }

}
