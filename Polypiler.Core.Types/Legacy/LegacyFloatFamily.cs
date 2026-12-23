using System.Collections.Generic;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Legacy;

/// <summary>The diagnostics of the legacy float formats (#896).</summary>
public static class LegacyFloatDiagnostics {

  /// <summary><c>PLY0208</c>: a <c>vaxf</c> constant that is the reserved operand.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ReservedOperand = new("PLY0208", DiagnosticSeverity.Error, ExitCode.InvalidSource, "vaxf constant {0} is a reserved operand", "types.legacyfloat.reserved-operand");

}

/// <summary>
/// The legacy float formats of #896, <c>ibm32</c> and <c>vaxf</c>: storage only, converted to and from
/// <c>f32</c> and <c>f64</c> with <c>FloatConvert</c>. Into <c>f64</c> every value is exact; out of
/// <c>f32</c> and <c>f64</c> a value may have no image (a NaN, an infinity, a magnitude beyond the
/// format), which the range policy of the conversion decides.
/// </summary>
public sealed class LegacyFloatFamily : IFloatFormatFamily {

  /// <summary>The family.</summary>
  public static LegacyFloatFamily Instance { get; } = new();

  private LegacyFloatFamily() { }

  /// <inheritdoc />
  public string Pattern => "ibm32 | vaxf";

  /// <inheritdoc />
  public IReadOnlyList<IFloatFormat> Formats { get; } = [IbmHexFloatFormat.Instance, VaxFFormat.Instance];

  /// <inheritdoc />
  public IReadOnlyList<ConversionContract> Conversions { get; } = [
    new(new("ibm32"), new("f64"), Exactness.Exact, "FloatConvert"),
    new(new("f64"), new("ibm32"), Exactness.Partial, "FloatConvert"),
    new(new("ibm32"), new("f32"), Exactness.Partial, "FloatConvert"),
    new(new("f32"), new("ibm32"), Exactness.Partial, "FloatConvert"),
    new(new("vaxf"), new("f64"), Exactness.Partial, "FloatConvert"),
    new(new("f64"), new("vaxf"), Exactness.Partial, "FloatConvert"),
    new(new("vaxf"), new("f32"), Exactness.Partial, "FloatConvert"),
    new(new("f32"), new("vaxf"), Exactness.Partial, "FloatConvert")
  ];

  /// <inheritdoc />
  public IFloatFormat? Parse(string spelling) => null;

}
