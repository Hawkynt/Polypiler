using System;
using System.Collections.Immutable;
using System.Globalization;

namespace Polypiler.Core.Types.ReducedPrecision;

/// <summary>
/// An OCP microscaling block (#889): <see cref="Count"/> elements of <see cref="Element"/> sharing one
/// <see cref="Scale"/>, spelled <c>mxfp4&lt;N&gt;</c> for <c>e2m1</c> elements under an <c>e8m0</c> scale.
/// An element means <c>element × 2^(scale − 127)</c> only with its scale, so a block is decoded and encoded
/// whole by <c>MxDecode</c> and <c>MxEncode</c>, never by <c>FloatConvert</c>.
/// </summary>
/// <param name="Element">The element format.</param>
/// <param name="Scale">The scale format.</param>
/// <param name="Count">The elements per block, 1..65536.</param>
public sealed record MxBlockDescriptor(TypeId Element, TypeId Scale, int Count) {

  /// <summary>The fewest elements of a block.</summary>
  public const int MinCount = 1;

  /// <summary>The most elements of a block.</summary>
  public const int MaxCount = 65536;

  /// <summary>The spelling prefix of an MXFP4 block.</summary>
  public const string Prefix = "mxfp4<";

  /// <summary>The spelling, <c>mxfp4&lt;N&gt;</c>.</summary>
  public string Spelling => $"{Prefix}{this.Count.ToString(CultureInfo.InvariantCulture)}>";

  /// <summary>The storage: the elements packed, then the scale.</summary>
  public int StorageBits => this.Count * ReducedPrecisionFamily.E2M1.StorageBits + ReducedPrecisionFamily.E8M0.StorageBits;

  /// <summary>The type descriptor of the block.</summary>
  public TypeDescriptor Descriptor => new(new(this.Spelling), TypeFamily.ReducedPrecisionFloat, this.StorageBits, 8, false, ComputeClass.StorageOnly,
    ImmutableDictionary<string, string>.Empty
      .Add("element", this.Element.Spelling)
      .Add("scale", this.Scale.Spelling)
      .Add("count", this.Count.ToString(CultureInfo.InvariantCulture)));

  /// <summary>The MXFP4 block of a count.</summary>
  /// <param name="count">The elements per block.</param>
  /// <returns>The block.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The count is outside 1..65536.</exception>
  public static MxBlockDescriptor Mxfp4(int count) {
    ArgumentOutOfRangeException.ThrowIfLessThan(count, MinCount);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxCount);
    return new(new("e2m1"), new("e8m0"), count);
  }

  /// <summary>Parses <c>mxfp4&lt;N&gt;</c>.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <param name="count">The count written, whether or not it is in range.</param>
  /// <returns>Whether the spelling has the shape <c>mxfp4&lt;digits&gt;</c>.</returns>
  public static bool TryParseCount(string spelling, out long count) {
    ArgumentNullException.ThrowIfNull(spelling);
    count = 0;
    if (!spelling.StartsWith(Prefix, StringComparison.Ordinal) || !spelling.EndsWith('>'))
      return false;
    var digits = spelling[Prefix.Length..^1];
    return digits.Length is > 0 and <= 18 && (digits == "0" || digits[0] != '0')
      && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out count);
  }

  /// <summary>The block a spelling names, or <see langword="null"/> for another spelling or a count out of range.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <returns>The block.</returns>
  public static MxBlockDescriptor? Parse(string spelling)
    => TryParseCount(spelling, out var count) && count is >= MinCount and <= MaxCount ? Mxfp4((int)count) : null;

  /// <summary>The diagnostic of a spelling that has the shape of a block but a count outside 1..65536, otherwise <see langword="null"/>.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <returns><c>PLY0215</c>, or <see langword="null"/>.</returns>
  public static Diagnostic? CheckCount(string spelling)
    => TryParseCount(spelling, out var count) && count is < MinCount or > MaxCount
      ? Diagnostic.Create(ReducedPrecisionDiagnostics.BlockScale, null, $"mx block count {count.ToString(CultureInfo.InvariantCulture)} is outside 1..65536")
      : null;

}

/// <summary>The type family <c>mxfp4&lt;N&gt;</c> of <see cref="MxBlockDescriptor"/>.</summary>
public sealed class MxBlockFamily : ITypeFamilyParser {

  /// <summary>The family.</summary>
  public static MxBlockFamily Instance { get; } = new();

  private MxBlockFamily() { }

  /// <inheritdoc />
  public string Pattern => "mxfp4<N>";

  /// <inheritdoc />
  public TypeDescriptor? Parse(string spelling) => MxBlockDescriptor.Parse(spelling)?.Descriptor;

}
