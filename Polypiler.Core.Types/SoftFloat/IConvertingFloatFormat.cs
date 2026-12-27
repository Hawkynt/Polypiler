using System;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// A format whose conversions from or to some other formats are not the exact value rounded once but
/// a rule of its own platform, such as the .NET decimal's 15-digit conversion from <c>f64</c>.
/// <see cref="FloatConversions.Convert"/> asks the destination, then the source, before it rounds.
/// </summary>
public interface IConvertingFloatFormat : IFloatFormat {

  /// <summary>Converts an encoding of another format into this one, or declines.</summary>
  /// <param name="from">The source format.</param>
  /// <param name="bits">The source encoding.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The result, or <see langword="null"/> for the exact value rounded once.</returns>
  FloatResult? ConvertFrom(IFloatFormat from, UInt128 bits, FloatContext context);

  /// <summary>Converts an encoding of this format into another one, or declines.</summary>
  /// <param name="bits">The source encoding.</param>
  /// <param name="to">The destination format.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The result, or <see langword="null"/> for the exact value rounded once.</returns>
  FloatResult? ConvertTo(UInt128 bits, IFloatFormat to, FloatContext context);

}
