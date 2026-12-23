using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Posit;

/// <summary>The diagnostics of the posits (#898).</summary>
public static class PositDiagnostics {

  /// <summary><c>PLY0214</c>: a <c>posit&lt;n,es&gt;</c> whose width is outside 2..64 or whose exponent size is outside 0..4.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InvalidParameters = new("PLY0214", DiagnosticSeverity.Error, ExitCode.InvalidSource, "invalid posit parameters n={0}, es={1}", "types.posit.parameters");

}

/// <summary>
/// The posits (#898): the named <c>posit8</c> (es 0), <c>posit16</c> (es 1) and <c>posit32</c> (es 2) of
/// SoftPosit and FrameworkExtensions, and the parametric <c>posit&lt;n,es&gt;</c> for n in 2..64 and es in
/// 0..4, a type of its own even where it has the parameters of a named one.
/// </summary>
public sealed partial class PositFamily : IFloatFormatFamily {

  /// <summary>The narrowest width.</summary>
  public const int MinBits = 2;

  /// <summary>The widest width.</summary>
  public const int MaxBits = 64;

  /// <summary>The largest exponent size.</summary>
  public const int MaxExponentBits = 4;

  /// <summary><c>posit8</c>, es 0.</summary>
  public static PositFormat Posit8 { get; } = new("posit8", 8, 0);

  /// <summary><c>posit16</c>, es 1.</summary>
  public static PositFormat Posit16 { get; } = new("posit16", 16, 1);

  /// <summary><c>posit32</c>, es 2.</summary>
  public static PositFormat Posit32 { get; } = new("posit32", 32, 2);

  /// <summary>The family.</summary>
  public static PositFamily Instance { get; } = new();

  private PositFamily() { }

  /// <inheritdoc />
  public string Pattern => "posit8 | posit16 | posit32 | posit<n,es>";

  /// <inheritdoc />
  public IReadOnlyList<IFloatFormat> Formats { get; } = [Posit8, Posit16, Posit32];

  /// <inheritdoc />
  public IReadOnlyList<ConversionContract> Conversions { get; } = [
    new(new("posit8"), new("f64"), Exactness.Exact, "FloatConvert"),
    new(new("posit16"), new("f64"), Exactness.Exact, "FloatConvert"),
    new(new("posit32"), new("f64"), Exactness.Exact, "FloatConvert"),
    new(new("posit8"), new("f32"), Exactness.Exact, "FloatConvert"),
    new(new("posit16"), new("f32"), Exactness.Exact, "FloatConvert"),
    new(new("posit32"), new("f32"), Exactness.Rounded, "FloatConvert"),
    new(new("f64"), new("posit8"), Exactness.Rounded, "FloatConvert"),
    new(new("f64"), new("posit16"), Exactness.Rounded, "FloatConvert"),
    new(new("f64"), new("posit32"), Exactness.Rounded, "FloatConvert"),
    new(new("f32"), new("posit8"), Exactness.Rounded, "FloatConvert"),
    new(new("f32"), new("posit16"), Exactness.Rounded, "FloatConvert"),
    new(new("f32"), new("posit32"), Exactness.Rounded, "FloatConvert"),
    new(new("i32"), new("posit32"), Exactness.Rounded, "IntToFloat"),
    new(new("i64"), new("posit32"), Exactness.Rounded, "IntToFloat"),
    new(new("posit32"), new("i32"), Exactness.Partial, "FloatToInt"),
    new(new("posit32"), new("i64"), Exactness.Partial, "FloatToInt")
  ];

  [GeneratedRegex(@"^posit<([1-9][0-9]{0,2}),(0|[1-9][0-9]?)>$", RegexOptions.CultureInvariant)]
  private static partial Regex Parametric();

  /// <summary>The format of a spelling <c>posit&lt;n,es&gt;</c>, or <see langword="null"/> for another spelling.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <returns>The format.</returns>
  /// <exception cref="TypeRegistryException"><c>PLY0214</c>: n is outside 2..64 or es outside 0..4.</exception>
  public IFloatFormat? Parse(string spelling) {
    if (Parametric().Match(spelling) is not { Success: true } match)
      return null;
    var bits = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    var exponentBits = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
    if (bits is < MinBits or > MaxBits || exponentBits > MaxExponentBits)
      throw new TypeRegistryException(PositDiagnostics.InvalidParameters, bits, exponentBits);
    return new PositFormat(spelling, bits, exponentBits);
  }

}
