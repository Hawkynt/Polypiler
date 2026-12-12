using System.Collections.Generic;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Decimal;

/// <summary>The diagnostics of the .NET decimal (#897).</summary>
public static class NetDecimalDiagnostics {

  /// <summary><c>PLY0211</c>: a <c>netdec</c> constant whose flags are no value: a scale above 28 or a reserved bit set.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InvalidConstant = new("PLY0211", DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "types.netdecimal.flags");

}

/// <summary>
/// The .NET decimal <c>netdec</c> (#897): its own family beside the IEEE decimals, never folded into
/// one of them. Integers convert in exactly and out truncating toward zero with a trap on overflow;
/// <c>f32</c> and <c>f64</c> convert by the runtime's 7- and 15-digit rule.
/// </summary>
public sealed class NetDecimalFamily : IFloatFormatFamily {

  /// <summary>The family.</summary>
  public static NetDecimalFamily Instance { get; } = new();

  private NetDecimalFamily() { }

  /// <inheritdoc />
  public string Pattern => "netdec";

  /// <inheritdoc />
  public IReadOnlyList<IFloatFormat> Formats { get; } = [NetDecimalFormat.Instance];

  /// <inheritdoc />
  public IReadOnlyList<ConversionContract> Conversions { get; } = [
    new(new("netdec"), new("f64"), Exactness.Rounded, "FloatConvert"),
    new(new("f64"), new("netdec"), Exactness.Partial, "FloatConvert"),
    new(new("netdec"), new("f32"), Exactness.Rounded, "FloatConvert"),
    new(new("f32"), new("netdec"), Exactness.Partial, "FloatConvert"),
    new(new("i32"), new("netdec"), Exactness.Exact, "IntToFloat"),
    new(new("i64"), new("netdec"), Exactness.Exact, "IntToFloat"),
    new(new("u64"), new("netdec"), Exactness.Exact, "IntToFloat"),
    new(new("netdec"), new("i32"), Exactness.Partial, "FloatToInt"),
    new(new("netdec"), new("i64"), Exactness.Partial, "FloatToInt"),
    new(new("netdec"), new("u64"), Exactness.Partial, "FloatToInt")
  ];

  /// <inheritdoc />
  public IFloatFormat? Parse(string spelling) => null;

}
