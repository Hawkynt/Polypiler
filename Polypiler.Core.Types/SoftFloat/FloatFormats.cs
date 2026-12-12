using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// A family of float formats as the type registry takes it: its fixed formats, a parser for the
/// parametric spellings it resolves on demand (such as <c>posit&lt;n,es&gt;</c>), and its conversion
/// contracts.
/// </summary>
public interface IFloatFormatFamily {

  /// <summary>The pattern of the family's spellings, for people.</summary>
  string Pattern { get; }

  /// <summary>The formats of fixed spelling.</summary>
  IReadOnlyList<IFloatFormat> Formats { get; }

  /// <summary>The conversion contracts the family registers; both ends are registered types.</summary>
  IReadOnlyList<ConversionContract> Conversions { get; }

  /// <summary>The format of a parametric spelling, or <see langword="null"/> when the spelling is none of the family's.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <returns>The format.</returns>
  IFloatFormat? Parse(string spelling);

}

/// <summary>The IEEE 754 binary32 and binary64 formats as software models (#116), the reference the wider and narrower formats convert through.</summary>
public sealed class IeeeBinaryFamily : IFloatFormatFamily {

  /// <summary>binary32, <c>f32</c>.</summary>
  public static BinaryFloatFormat Binary32 { get; } = new(BinaryFloatFormat.Describe("f32", 32, 32, ComputeClass.Arithmetic, 8, 23), 8, 23);

  /// <summary>binary64, <c>f64</c>.</summary>
  public static BinaryFloatFormat Binary64 { get; } = new(BinaryFloatFormat.Describe("f64", 64, 64, ComputeClass.Arithmetic, 11, 52), 11, 52);

  /// <summary>The one instance; after the formats, which its list holds.</summary>
  public static IeeeBinaryFamily Instance { get; } = new();

  private IeeeBinaryFamily() { }

  /// <inheritdoc />
  public string Pattern => "f32, f64";

  /// <inheritdoc />
  public IReadOnlyList<IFloatFormat> Formats { get; } = [Binary32, Binary64];

  /// <inheritdoc />
  public IReadOnlyList<ConversionContract> Conversions { get; } = [
    new(new("f32"), new("f64"), Exactness.Exact, "FloatConvert"),
    new(new("f64"), new("f32"), Exactness.Rounded, "FloatConvert")
  ];

  /// <inheritdoc />
  public IFloatFormat? Parse(string spelling) => null;

}

/// <summary>
/// The float formats Polypiler models, by spelling: the families of <see cref="Families"/>, in order.
/// <see cref="TypeRegistry.CreateDefault"/> registers their types and contracts; <see cref="Find"/>
/// gives the model of a spelling. Every member may be called from several threads.
/// </summary>
public static class FloatFormats {

  private static readonly ConcurrentDictionary<string, IFloatFormat?> _parsed = new(StringComparer.Ordinal);

  /// <summary>Every family, one line each: a numeric-format issue adds its family here.</summary>
  public static IReadOnlyList<IFloatFormatFamily> Families { get; } = [
    IeeeBinaryFamily.Instance,
    Legacy.LegacyFloatFamily.Instance,
    IeeeHalfQuadFamily.Instance,
    Decimal.NetDecimalFamily.Instance,
    Extended80Family.Instance,
    Posit.PositFamily.Instance,
    ReducedPrecision.ReducedPrecisionFamily.Instance
  ];

  private static readonly Dictionary<string, IFloatFormat> _fixed = Families
    .SelectMany(family => family.Formats)
    .ToDictionary(format => format.Descriptor.Id.Spelling, StringComparer.Ordinal);

  /// <summary>Every format of fixed spelling, in the order of the families.</summary>
  public static IEnumerable<IFloatFormat> All => Families.SelectMany(family => family.Formats);

  /// <summary>The format of a spelling, fixed or parametric, or <see langword="null"/> for none.</summary>
  /// <param name="spelling">The canonical spelling.</param>
  /// <returns>The format.</returns>
  public static IFloatFormat? Find(string spelling) {
    ArgumentNullException.ThrowIfNull(spelling);
    return _fixed.TryGetValue(spelling, out var format)
      ? format
      : _parsed.GetOrAdd(spelling, text => Families.Select(family => family.Parse(text)).FirstOrDefault(parsed => parsed is not null));
  }

  /// <summary>The format of a spelling.</summary>
  /// <param name="spelling">The canonical spelling.</param>
  /// <returns>The format.</returns>
  /// <exception cref="TypeRegistryException"><c>PLY0200</c>: no float format has the spelling.</exception>
  public static IFloatFormat Require(string spelling) => Find(spelling) ?? throw new TypeRegistryException(TypeDiagnostics.Unknown, spelling);

  /// <summary>Registers every family with a registry: the fixed formats' types, a type family for the parametric spellings, the conversion contracts.</summary>
  /// <param name="registry">The registry.</param>
  public static void RegisterWith(TypeRegistry registry) {
    ArgumentNullException.ThrowIfNull(registry);
    foreach (var family in Families) {
      foreach (var format in family.Formats)
        registry.Register(format.Descriptor);
      registry.RegisterFamily(new Parser(family));
    }

    foreach (var contract in Families.SelectMany(family => family.Conversions))
      registry.RegisterConversion(contract);
  }

  /// <summary>The type family of a format family's parametric spellings.</summary>
  private sealed class Parser(IFloatFormatFamily family) : ITypeFamilyParser {

    public string Pattern => family.Pattern;

    public TypeDescriptor? Parse(string spelling) => family.Parse(spelling) is null ? null : Find(spelling)?.Descriptor;

  }

}
