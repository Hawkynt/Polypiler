using System;
using System.Numerics;

namespace Polypiler.Permutation.Multiply;

/// <summary>
/// A multiply used as a bit routing: the value <c>((((x &amp; PreMask) &gt;&gt; PreShift) · Multiplier) mod
/// 2^Width &gt;&gt; PostShift) &amp; PostMask</c>. BitPerm's <c>mul_r</c> shifts before the multiply, its
/// <c>mul_l</c> after it, so at most one of the shifts is non-zero. <see cref="Evaluate"/> is the exact
/// modular product with every carry - the only value of the form anything may use.
/// </summary>
/// <param name="Width">The width of the value, 1 to 64.</param>
/// <param name="PreMask">The input bits that take part.</param>
/// <param name="PreShift">The shift towards the bottom before the multiply.</param>
/// <param name="Multiplier">The constant multiplier.</param>
/// <param name="PostShift">The shift towards the bottom after the multiply.</param>
/// <param name="PostMask">The output bits kept.</param>
public sealed record MultiplyForm(int Width, BigInteger PreMask, int PreShift, BigInteger Multiplier, int PostShift, BigInteger PostMask) {

  /// <summary>The widest form: the widest multiply the targets have.</summary>
  public const int MaxWidth = 64;

  private readonly bool _valid = Validate(Width, PreMask, PreShift, Multiplier, PostShift, PostMask);

  /// <summary>Every bit of the width set.</summary>
  public BigInteger Mask => (BigInteger.One << this.Width) - 1;

  /// <summary>The exact value of the form for an input: the product modulo 2^width, carries and all.</summary>
  /// <param name="input">The input; bits above the width are ignored.</param>
  /// <returns>The value.</returns>
  public BigInteger Evaluate(BigInteger input) {
    _ = this._valid;
    var product = (((input & this.PreMask & this.Mask) >> this.PreShift) * this.Multiplier) & this.Mask;
    return (product >> this.PostShift) & this.PostMask;
  }

  private static bool Validate(int width, BigInteger preMask, int preShift, BigInteger multiplier, int postShift, BigInteger postMask) {
    if (width is < 1 or > MaxWidth)
      throw new ArgumentException($"A multiply form is 1 to {MaxWidth} bits wide, not {width}.", nameof(width));

    var all = (BigInteger.One << width) - 1;
    foreach (var (name, value) in new[] { (nameof(preMask), preMask), (nameof(multiplier), multiplier), (nameof(postMask), postMask) })
      if (value.Sign < 0 || value > all)
        throw new ArgumentException($"The {name} 0x{value:X} does not fit {width} bits.", name);

    if (preShift < 0 || preShift >= width || postShift < 0 || postShift >= width)
      throw new ArgumentException($"A shift lies in 0..{width - 1}, not {preShift} and {postShift}.", preShift < 0 || preShift >= width ? nameof(preShift) : nameof(postShift));
    if (preShift != 0 && postShift != 0)
      throw new ArgumentException("A multiply form shifts before the multiply or after it, not both.", nameof(postShift));

    return true;
  }

}
