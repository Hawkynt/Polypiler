using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;

namespace Polypiler.Core.Types;

/// <summary>
/// The binary integers <c>u&lt;N&gt;</c> and <c>i&lt;N&gt;</c> for every width <c>N</c> from 1 to
/// <see cref="MaxBits"/>, converted from the integer lattice of PB-Compiler's <c>IrType</c> (see
/// THIRD-PARTY-NOTICE.PB-Compiler.txt): one integer kind of a width, with signedness an
/// <i>interpretation</i> of the same storage that the spelling carries as <c>u</c> or <c>i</c>.
/// Unlike there, every width is a type and <c>u1</c> is not <c>i1</c>; no instance is made before it is
/// asked for.
/// </summary>
public sealed class IntegerFamily : ITypeFamilyParser {

  /// <summary>The widest integer, in bits: the widest LLVM's <c>iN</c> allows is 2^23 − 1, and a width over 65 536 is no type anybody spells.</summary>
  public const int MaxBits = 65536;

  /// <summary>The widest natural alignment, in bits: an integer wider than that is laid out as words of it until #895 chooses wider layouts.</summary>
  public const int MaxAlignmentBits = 64;

  /// <summary>The one instance.</summary>
  public static IntegerFamily Instance { get; } = new();

  private IntegerFamily() { }

  /// <inheritdoc />
  public string Pattern => "u<N>, i<N>";

  /// <inheritdoc />
  public TypeDescriptor? Parse(string spelling) {
    if (spelling is not ['u' or 'i', >= '1' and <= '9', ..] || spelling.Length > 6)
      return null;

    foreach (var digit in spelling.AsSpan(1))
      if (digit is < '0' or > '9')
        return null;

    var bits = int.Parse(spelling.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);
    return bits > MaxBits ? null : Of(bits, spelling[0] == 'i');
  }

  /// <summary>The descriptor of an integer.</summary>
  /// <param name="bits">The width, 1 to <see cref="MaxBits"/>.</param>
  /// <param name="signed">Whether it is signed.</param>
  /// <returns>The descriptor of <c>i&lt;bits&gt;</c> or <c>u&lt;bits&gt;</c>.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The width is outside 1 to <see cref="MaxBits"/>.</exception>
  public static TypeDescriptor Of(int bits, bool signed) {
    ArgumentOutOfRangeException.ThrowIfLessThan(bits, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(bits, MaxBits);
    var alignment = (int)Math.Min(Math.Max(BitOperations.RoundUpToPowerOf2((uint)bits), 8u), MaxAlignmentBits);
    return new(
      new((signed ? "i" : "u") + bits.ToString(CultureInfo.InvariantCulture)),
      TypeFamily.Integer,
      bits,
      alignment,
      bits > 8,
      ComputeClass.Arithmetic,
      ImmutableDictionary<string, string>.Empty.Add(TypeDescriptor.Signed, signed ? "true" : "false"));
  }

}
