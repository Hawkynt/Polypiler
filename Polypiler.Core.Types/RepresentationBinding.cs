using System;

namespace Polypiler.Core.Types;

/// <summary>
/// The five layers of a value's type (PRD §4.4): what it means, the fewest bits that hold every value
/// it takes, and the types it is stored in, computed in and passed across an ABI as. A layer may differ
/// from the semantic type only where the difference is not observable, which the pass that changes it
/// proves (#371, #259, #76); <see cref="Of"/> makes the binding no pass has changed yet.
/// </summary>
/// <param name="Semantic">The type the value means.</param>
/// <param name="MinimumBits">The fewest bits that hold every value it takes.</param>
/// <param name="Storage">The type it is stored in.</param>
/// <param name="Execution">The type it is computed in.</param>
/// <param name="Abi">The type it crosses an ABI as.</param>
public sealed record RepresentationBinding(TypeId Semantic, int MinimumBits, TypeId Storage, TypeId Execution, TypeId Abi) {

  /// <summary>The binding of a type on every layer: the semantic type itself, and its storage bits as the minimum.</summary>
  /// <param name="type">The semantic type.</param>
  /// <returns>The binding.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="type"/> is <see langword="null"/>.</exception>
  public static RepresentationBinding Of(TypeDescriptor type) {
    ArgumentNullException.ThrowIfNull(type);
    return new(type.Id, type.StorageBits, type.Id, type.Id, type.Id);
  }

}
