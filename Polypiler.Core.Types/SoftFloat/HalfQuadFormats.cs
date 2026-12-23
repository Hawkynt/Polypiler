using System.Collections.Generic;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>IEEE 754 binary16, <c>f16</c> (#384): 5 exponent bits, 10 fraction bits, the codec of <see cref="BinaryFloatFormat"/>.</summary>
public sealed class Binary16Format : BinaryFloatFormat {

  /// <summary>The one instance.</summary>
  public static Binary16Format Instance { get; } = new();

  private Binary16Format() : base(Describe("f16", 16, 16, ComputeClass.Arithmetic, 5, 10), 5, 10) { }

}

/// <summary>IEEE 754 binary128, <c>f128</c> (#384): 15 exponent bits, 112 fraction bits, the codec of <see cref="BinaryFloatFormat"/>.</summary>
public sealed class Binary128Format : BinaryFloatFormat {

  /// <summary>The one instance.</summary>
  public static Binary128Format Instance { get; } = new();

  private Binary128Format() : base(Describe("f128", 128, 128, ComputeClass.Arithmetic, 15, 112), 15, 112) { }

}

/// <summary>
/// The IEEE 754 interchange formats around binary32 and binary64 (#384): binary16 and binary128. A
/// widening among binary16, binary32, binary64 and binary128 is exact, a narrowing rounded.
/// </summary>
public sealed class IeeeHalfQuadFamily : IFloatFormatFamily {

  /// <summary>The one instance.</summary>
  public static IeeeHalfQuadFamily Instance { get; } = new();

  private IeeeHalfQuadFamily() { }

  /// <inheritdoc />
  public string Pattern => "f16, f128";

  /// <inheritdoc />
  public IReadOnlyList<IFloatFormat> Formats { get; } = [Binary16Format.Instance, Binary128Format.Instance];

  /// <inheritdoc />
  public IReadOnlyList<ConversionContract> Conversions { get; } = [
    new(new("f16"), new("f32"), Exactness.Exact, "FloatConvert"),
    new(new("f16"), new("f64"), Exactness.Exact, "FloatConvert"),
    new(new("f16"), new("f128"), Exactness.Exact, "FloatConvert"),
    new(new("f32"), new("f128"), Exactness.Exact, "FloatConvert"),
    new(new("f64"), new("f128"), Exactness.Exact, "FloatConvert"),
    new(new("f32"), new("f16"), Exactness.Rounded, "FloatConvert"),
    new(new("f64"), new("f16"), Exactness.Rounded, "FloatConvert"),
    new(new("f128"), new("f16"), Exactness.Rounded, "FloatConvert"),
    new(new("f128"), new("f32"), Exactness.Rounded, "FloatConvert"),
    new(new("f128"), new("f64"), Exactness.Rounded, "FloatConvert")
  ];

  /// <inheritdoc />
  public IFloatFormat? Parse(string spelling) => null;

}
