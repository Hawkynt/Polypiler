using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.ReducedPrecision;

/// <summary>The diagnostics of the reduced-precision floats (#889).</summary>
public static class ReducedPrecisionDiagnostics {

  /// <summary><c>PLY0215</c>: an <c>mxfp4</c> element converted without its block scale, or a block count outside 1..65536.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor BlockScale = new("PLY0215", DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "types.reducedprecision.block-scale");

}

/// <summary>
/// The reduced-precision floats of #889: the OCP formats <c>e4m3</c>, <c>e2m1</c> and <c>e8m0</c>,
/// <c>bf16</c>, and the FrameworkExtensions layouts <c>bf8</c>, <c>bf32</c>, <c>bf64</c>, <c>quarter</c>
/// and <c>tf32</c>, each a <see cref="SmallFloatFormat"/>. All are storage only but <c>bf16</c>, which
/// computes as hardware does. Each converts to and from <c>f32</c> and <c>f64</c> with
/// <c>FloatConvert</c>; a conversion into a format without infinity is partial, its range policy decides
/// what a value without an image becomes.
/// </summary>
public sealed class ReducedPrecisionFamily : IFloatFormatFamily {

  /// <summary>OCP FP8 E4M3: 1/4/3, bias 7, no infinity, NaN only at S.1111.111.</summary>
  public static SmallFloatFormat E4M3 { get; } = new("e4m3", 4, 3, 7, hasInfinity: false, SmallFloatNan.AllOnes);

  /// <summary>OCP FP4 E2M1: 1/2/1, bias 1, neither infinity nor NaN.</summary>
  public static SmallFloatFormat E2M1 { get; } = new("e2m1", 2, 1, 1, hasInfinity: false, SmallFloatNan.None);

  /// <summary>OCP E8M0: an unsigned 8-bit exponent, bias 127, 0xFF NaN.</summary>
  public static SmallFloatFormat E8M0 { get; } = new("e8m0", 8, 0, 127, hasInfinity: false, SmallFloatNan.ExponentAllOnes, signed: false);

  /// <summary>BFloat16: the top half of binary32, arithmetic.</summary>
  public static SmallFloatFormat BF16 { get; } = new("bf16", 8, 7, 127, hasInfinity: true, SmallFloatNan.Ieee, compute: ComputeClass.Arithmetic);

  /// <summary>The family; declared after the formats it lists, which static initialization needs first.</summary>
  public static ReducedPrecisionFamily Instance { get; } = new();

  private ReducedPrecisionFamily() {
    this.Formats = [
      E4M3, E2M1, E8M0, BF16,
      new SmallFloatFormat("bf8", 5, 2, 15, hasInfinity: true, SmallFloatNan.Ieee),
      new SmallFloatFormat("bf32", 11, 20, 1023, hasInfinity: true, SmallFloatNan.Ieee),
      new SmallFloatFormat("bf64", 15, 48, 16383, hasInfinity: true, SmallFloatNan.Ieee),
      new SmallFloatFormat("quarter", 5, 2, 15, hasInfinity: true, SmallFloatNan.Ieee),
      new SmallFloatFormat("tf32", 8, 10, 127, hasInfinity: true, SmallFloatNan.Ieee, storageBits: 32)
    ];
    this.Conversions = [.. this.Formats.Cast<SmallFloatFormat>().SelectMany(Contracts)];
  }

  /// <inheritdoc />
  public string Pattern => "e4m3 | e2m1 | e8m0 | bf16 | bf8 | bf32 | bf64 | quarter | tf32";

  /// <inheritdoc />
  public IReadOnlyList<IFloatFormat> Formats { get; }

  /// <inheritdoc />
  public IReadOnlyList<ConversionContract> Conversions { get; }

  /// <inheritdoc />
  public IFloatFormat? Parse(string spelling) => null;

  /// <summary>
  /// The four conversions of a format with <c>f32</c> (precision 24, exponents −126..127) and <c>f64</c>
  /// (53, −1022..1023): exact out of the format where the target holds every value, partial into a
  /// format without infinity, rounded otherwise.
  /// </summary>
  private static IEnumerable<ConversionContract> Contracts(SmallFloatFormat format) {
    var id = format.Descriptor.Id;
    foreach (var (target, precision, maxExponent, minQuantum) in new[] { ("f32", 24, 127, -149), ("f64", 53, 1023, -1074) }) {
      var formatMax = (1 << format.ExponentBits) - (format.HasInfinity || format.Nan == SmallFloatNan.ExponentAllOnes ? 2 : 1) - format.Bias;
      var formatMin = format.HasSubnormals ? 1 - format.Bias - format.MantissaBits : -format.Bias;
      var fits = format.MantissaBits + 1 <= precision && formatMax <= maxExponent && formatMin >= minQuantum;
      yield return new(id, new(target), fits ? Exactness.Exact : Exactness.Rounded, "FloatConvert");
      yield return new(new(target), id, format.HasInfinity ? Exactness.Rounded : Exactness.Partial, "FloatConvert");
    }
  }

}
