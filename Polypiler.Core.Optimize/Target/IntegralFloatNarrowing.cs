using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Target;

/// <summary>
/// O0030 as the legalizations of the backends run it (#264, #2673): the expressions of integral floats
/// converted to an integer or compared, the float variables they write and the functions of their
/// results, computed with the integers of the target (<see cref="IrIntegralFloats"/>).
/// </summary>
public static class IntegralFloatNarrowing {

  /// <summary>The optimization number every backend that narrows shares.</summary>
  public static PassEntry Entry { get; } = new("O0030", "integral float narrowing", PassStage.Target, PassKind.Optional);

  /// <summary>The module narrowed when the options let O0030 run; the module itself otherwise.</summary>
  /// <param name="module">The module.</param>
  /// <param name="integer">The integers of the target: <see cref="IrType.BigInt"/> or <see cref="IrType.I64"/>.</param>
  /// <param name="passes">Which passes run; <see cref="TargetPassOptions.Default"/> when <see langword="null"/>.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module, IrType integer, TargetPassOptions? passes) {
    ArgumentNullException.ThrowIfNull(module);
    passes ??= TargetPassOptions.Default;
    return passes.Level == OptimizationLevel.None || passes.Disabled.Contains(Entry.Id) ? module : IrIntegralFloats.Lower(module, integer);
  }

}
