using System;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Polypiler.Core.Types;

/// <summary>What kind of value a type describes: the family its descriptor belongs to.</summary>
public enum TypeFamily {

  /// <summary>No value.</summary>
  Void,

  /// <summary>A truth value.</summary>
  Boolean,

  /// <summary>A binary integer of a width and a signedness (<c>u&lt;N&gt;</c>, <c>i&lt;N&gt;</c>, <c>iptr</c>, <c>uptr</c>).</summary>
  Integer,

  /// <summary>A binary floating-point number (IEEE 754 binary, x87 extended).</summary>
  BinaryFloat,

  /// <summary>A decimal floating-point number (IEEE 754 decimal, the .NET decimal).</summary>
  DecimalFloat,

  /// <summary>A floating-point format of a legacy machine (MBF, IBM hexadecimal, VAX).</summary>
  LegacyFloat,

  /// <summary>A floating-point format of reduced precision (FP8, FP4, bfloat16).</summary>
  ReducedPrecisionFloat,

  /// <summary>A fixed-point number (Q formats).</summary>
  FixedPoint,

  /// <summary>A posit.</summary>
  Posit,

  /// <summary>A binary-coded decimal integer.</summary>
  DecimalInteger,

  /// <summary>An integer under a reversible encoding (ZigZag, Gray).</summary>
  EncodedInteger,

  /// <summary>Text in an encoding.</summary>
  EncodedText,

  /// <summary>A point in time in an epoch and a unit.</summary>
  Timestamp,

  /// <summary>An audio sample.</summary>
  Sample,

  /// <summary>A pointer.</summary>
  Pointer,

  /// <summary>An aggregate: an array, a record.</summary>
  Aggregate,

  /// <summary>A vector of lanes.</summary>
  Vector,

  /// <summary>A tensor.</summary>
  Tensor,

  /// <summary>A value whose bits nothing but its own operations reads: an exception, a scope.</summary>
  Opaque

}

/// <summary>What the operations may do with a value of a type.</summary>
public enum ComputeClass {

  /// <summary>Operations compute on it directly.</summary>
  Arithmetic,

  /// <summary>It is only stored and loaded; a computation converts it to an arithmetic type first.</summary>
  StorageOnly,

  /// <summary>Only the operations of its own family touch it.</summary>
  Opaque

}

/// <summary>
/// What the bits of a type mean, independent of any language's name for it (#133): its family, the
/// bits it is stored in, their alignment and whether their order depends on the target.
/// </summary>
/// <param name="Id">The identity.</param>
/// <param name="Family">The family.</param>
/// <param name="StorageBits">The bits a value is stored in, 0 or more; 0 for no value and for a width the target decides.</param>
/// <param name="AlignmentBits">The alignment of the storage, in bits; a power of two.</param>
/// <param name="ByteOrderSensitive">Whether the order of the bytes of the storage depends on the target.</param>
/// <param name="Compute">What the operations may do with a value.</param>
/// <param name="Parameters">The family's parameters by name, such as <c>signed</c> of an integer.</param>
public sealed record TypeDescriptor(
  TypeId Id,
  TypeFamily Family,
  int StorageBits,
  int AlignmentBits,
  bool ByteOrderSensitive,
  ComputeClass Compute,
  ImmutableDictionary<string, string> Parameters) {

  /// <summary>The parameter of an integer that says whether it is signed: <c>true</c> or <c>false</c>.</summary>
  public const string Signed = "signed";

  /// <summary>The parameter of a type whose width the target decides; its value is <see cref="TargetWidth"/>.</summary>
  public const string Width = "width";

  /// <summary>The value of <see cref="Width"/> for a width the target decides.</summary>
  public const string TargetWidth = "target";

  /// <summary>The parameters each family requires, with the values each may take; a family not listed requires none.</summary>
  private static readonly ImmutableDictionary<TypeFamily, ImmutableArray<(string Name, ImmutableArray<string> Values)>> _required =
    ImmutableDictionary<TypeFamily, ImmutableArray<(string Name, ImmutableArray<string> Values)>>.Empty
      .Add(TypeFamily.Integer, [(Signed, ["true", "false"])]);

  /// <summary>A parameter, or <see langword="null"/> when the descriptor has none of the name.</summary>
  /// <param name="name">The name.</param>
  /// <returns>The value, or <see langword="null"/>.</returns>
  public string? Parameter(string name) => this.Parameters.GetValueOrDefault(name);

  /// <summary>Whether the type is an integer whose <see cref="Signed"/> parameter is <c>true</c>.</summary>
  public bool IsSigned => this.Family == TypeFamily.Integer && this.Parameter(Signed) == "true";

  /// <summary>
  /// What is wrong with the descriptor, or <see langword="null"/> when nothing is: a spelling that is
  /// not canonical, negative storage bits, an alignment that is no power of two, a parameter the family
  /// requires that is missing or has a value it may not take.
  /// </summary>
  /// <returns>The reason, or <see langword="null"/>.</returns>
  public string? Problem() {
    if (!TypeId.IsSpelling(this.Id.Spelling))
      return "the spelling is not lower-case ASCII";
    if (this.StorageBits < 0)
      return $"storage bits {this.StorageBits} are negative";
    if (this.AlignmentBits <= 0 || !BitOperations.IsPow2(this.AlignmentBits))
      return $"alignment {this.AlignmentBits} is not a power of two";
    if (!Enum.IsDefined(this.Family))
      return $"family {(int)this.Family} is not defined";
    if (!Enum.IsDefined(this.Compute))
      return $"compute class {(int)this.Compute} is not defined";

    if (_required.TryGetValue(this.Family, out var required))
      foreach (var (name, values) in required)
        if (this.Parameter(name) is not { } value)
          return $"parameter '{name}' is missing";
        else if (!values.Contains(value))
          return $"parameter '{name}' is '{value}', expected {string.Join(" or ", values)}";

    return null;
  }

  /// <summary>Equality of every member, the parameters compared by content.</summary>
  /// <param name="other">The other descriptor.</param>
  /// <returns>Whether both say the same.</returns>
  public bool Equals(TypeDescriptor? other)
    => other is not null
      && this.Id == other.Id
      && this.Family == other.Family
      && this.StorageBits == other.StorageBits
      && this.AlignmentBits == other.AlignmentBits
      && this.ByteOrderSensitive == other.ByteOrderSensitive
      && this.Compute == other.Compute
      && this.Parameters.Count == other.Parameters.Count
      && this.Parameters.All(entry => other.Parameters.TryGetValue(entry.Key, out var value) && value == entry.Value);

  /// <inheritdoc />
  public override int GetHashCode() => HashCode.Combine(this.Id, this.Family, this.StorageBits, this.AlignmentBits);

}
