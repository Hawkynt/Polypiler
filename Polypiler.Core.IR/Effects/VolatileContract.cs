using System;

namespace Polypiler.Core.IR;

/// <summary>
/// What a transformation may do with an access through a volatile pointer or view (#146, ADR 0012
/// decision 2), asked of the effect summaries of the pieces of code it moves, merges or drops. A volatile
/// access happens exactly as the program says, as often, in order and at its width (ISO C §5.1.2.3 ¶6):
/// it is never eliminated, duplicated, forwarded or resized, and it swaps only with code that touches no
/// storage and cannot trap. Code without a volatile access gets the answers of the plain effect model.
/// </summary>
public static class VolatileContract {

  /// <summary>Whether code whose value nobody reads may go: never one with a volatile access.</summary>
  /// <param name="effects">The summary of the code.</param>
  public static bool MayEliminate(IrEffects effects) {
    ArgumentNullException.ThrowIfNull(effects);
    return effects.Volatile.Count == 0 && effects.IsRemovable;
  }

  /// <summary>Whether code may run more often than written - hoisted into two branches, rematerialised, unrolled into a copy: never one with a volatile access.</summary>
  /// <param name="effects">The summary of the code.</param>
  public static bool MayDuplicate(IrEffects effects) {
    ArgumentNullException.ThrowIfNull(effects);
    return effects.Volatile.Count == 0;
  }

  /// <summary>Whether a load may take the value a store wrote instead of reading it again: never when either is volatile.</summary>
  /// <param name="store">The summary of the store.</param>
  /// <param name="load">The summary of the load.</param>
  public static bool MayForward(IrEffects store, IrEffects load) {
    ArgumentNullException.ThrowIfNull(store);
    ArgumentNullException.ThrowIfNull(load);
    return store.Volatile.Count == 0 && load.Volatile.Count == 0;
  }

  /// <summary>
  /// Whether two pieces of code may swap. Beside a volatile access, only code that touches no storage and
  /// cannot trap may: arithmetic on locals moves across it, another access of any kind does not.
  /// </summary>
  /// <param name="first">The summary of the piece that runs first.</param>
  /// <param name="second">The summary of the piece that runs second.</param>
  public static bool MayReorder(IrEffects first, IrEffects second) {
    ArgumentNullException.ThrowIfNull(first);
    ArgumentNullException.ThrowIfNull(second);
    if (first.Volatile.Count == 0 && second.Volatile.Count == 0)
      return first.Commutes(second);

    var other = first.Volatile.Count == 0 ? first : second.Volatile.Count == 0 ? second : null;
    return other is { ReadsAnything: false, WritesAnything: false, MayTrap: false };
  }

  /// <summary>
  /// Whether two pieces of code may swap under a compatibility contract (ADR 0014). A volatile or device
  /// access keeps its order at every level, as <see cref="MayReorder(IrEffects, IrEffects)"/> says; the
  /// contract decides about ordinary memory. Every available level keeps memory at effect points and the
  /// order of external effects, which the effect model keeps already, so the answer is the effect model's.
  /// </summary>
  /// <param name="first">The summary of the piece that runs first.</param>
  /// <param name="second">The summary of the piece that runs second.</param>
  /// <param name="contract">What the translation keeps.</param>
  public static bool MayReorder(IrEffects first, IrEffects second, CompatibilityContract contract) {
    // A looser level, one that let memory between effects or external effects move, would answer here.
    ArgumentNullException.ThrowIfNull(contract);
    return MayReorder(first, second);
  }

  /// <summary>
  /// Whether an access may be split, widened or narrowed under a compatibility contract (ADR 0014): never
  /// a volatile one, and an access of ordinary memory not where the contract keeps
  /// <see cref="CompatibilityDimension.AccessWidths"/>. Code that touches no storage has no width to keep.
  /// </summary>
  /// <param name="effects">The summary of the accesses.</param>
  /// <param name="contract">What the translation keeps.</param>
  public static bool MayResize(IrEffects effects, CompatibilityContract contract) {
    ArgumentNullException.ThrowIfNull(contract);
    return MayResize(effects) && !(contract.Keeps(CompatibilityDimension.AccessWidths) && (effects.ReadsAnything || effects.WritesAnything));
  }

  /// <summary>Whether an access may be split, widened or narrowed - two bytes read as one word, a word as two halves: never a volatile one.</summary>
  /// <param name="effects">The summary of the access.</param>
  public static bool MayResize(IrEffects effects) {
    ArgumentNullException.ThrowIfNull(effects);
    return effects.Volatile.Count == 0;
  }

}
