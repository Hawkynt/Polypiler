using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>Whether a PowerBASIC procedure returns a value.</summary>
public enum PowerBasicProcedure {

  /// <summary>A <c>FUNCTION</c>, whose name carries the suffix of its result type.</summary>
  Function,

  /// <summary>A <c>SUB</c>, which returns nothing.</summary>
  Sub

}

/// <summary>A row of the type table: a PowerBASIC type, the suffix that names it, its image type and how many bytes a variable of it occupies.</summary>
/// <param name="Type">The type's name as <c>AS</c> writes it, such as <c>INTEGER</c>.</param>
/// <param name="Suffix">The suffix of a function returning it, such as <c>%</c>.</param>
/// <param name="Image">The image type its values travel as.</param>
/// <param name="Size">The bytes a variable occupies; 0 for <c>STRING</c>, whose image carries its own length.</param>
public sealed record PowerBasicType(string Type, string Suffix, ImageType Image, int Size);

/// <summary>A parameter of a canonical <c>DECLARE</c> line.</summary>
/// <param name="Name">The parameter's name.</param>
/// <param name="Type">Its row of the type table.</param>
/// <param name="ByValue">Whether it is <c>BYVAL</c>.</param>
/// <param name="IsArray">Whether it is an array parameter <c>v() AS T</c>.</param>
public sealed record PowerBasicParameter(string Name, PowerBasicType Type, bool ByValue, bool IsArray) {

  /// <summary>The image type of the argument: the type's, or a <c>seq</c> of it for an array.</summary>
  public ImageType Image => this.IsArray ? ImageType.Seq(this.Type.Image) : this.Type.Image;

}

/// <summary>A canonical <c>DECLARE</c> line: <c>DECLARE FUNCTION &lt;name&gt;&lt;suffix&gt;(&lt;params&gt;)</c> or <c>DECLARE SUB &lt;name&gt;(&lt;params&gt;)</c>.</summary>
/// <param name="Kind">Function or sub.</param>
/// <param name="Name">The procedure's name without the suffix.</param>
/// <param name="Result">The result's row of the type table; <see langword="null"/> for a sub.</param>
/// <param name="Parameters">The parameters, in order.</param>
public sealed record PowerBasicDeclaration(PowerBasicProcedure Kind, string Name, PowerBasicType? Result, IReadOnlyList<PowerBasicParameter> Parameters) {

  /// <summary>The name a call writes: the name with the result's suffix for a function.</summary>
  public string CallName => this.Name + this.Result?.Suffix;

}

/// <summary>
/// What a PowerBASIC call needs besides its images (#248): the canonical <c>DECLARE</c> line of the
/// export, the table from PowerBASIC types to image types, the rule that the caller's signature agrees
/// with that line, and the table from run-time error numbers to trap classes. The signature always
/// comes from the caller; the <c>DECLARE</c> line only checks it.
/// </summary>
public static partial class PowerBasicSignature {

  /// <summary>
  /// The type table: <c>BYTE WORD INTEGER DWORD LONG QUAD SINGLE DOUBLE</c> are <c>u8 u16 i16 u32 i32
  /// i64 f32 f64</c>, <c>EXT</c> the ten stored x87 bytes as <c>record{significand:u64,signexp:u16}</c>,
  /// <c>STRING</c> <c>bytes</c>.
  /// </summary>
  public static IReadOnlyList<PowerBasicType> Types { get; } = [
    new("BYTE", "?", ImageType.U8, 1),
    new("WORD", "??", ImageType.U16, 2),
    new("INTEGER", "%", ImageType.I16, 2),
    new("DWORD", "???", ImageType.U32, 4),
    new("LONG", "&", ImageType.I32, 4),
    new("QUAD", "&&", ImageType.I64, 8),
    new("SINGLE", "!", ImageType.F32, 4),
    new("DOUBLE", "#", ImageType.F64, 8),
    new("EXT", "##", ImageType.Parse("record{significand:u64,signexp:u16}"), 10),
    new("STRING", "$", ImageType.Bytes, 0)
  ];

  /// <summary>
  /// The trap table: the run-time error numbers <c>ERR</c> with a trap class of their own; every other
  /// number <c>n</c> is <c>other:n</c>. The native name of a trap is the number.
  /// </summary>
  public static IReadOnlyDictionary<int, TrapKind> Traps { get; } = new Dictionary<int, TrapKind> {
    [5] = TrapKind.InvalidArgument,
    [6] = TrapKind.Overflow,
    [9] = TrapKind.Bounds,
    [11] = TrapKind.DivideByZero,
    [255] = TrapKind.Unreachable
  };

  /// <summary>The trap class of a run-time error number.</summary>
  /// <param name="error">The value of <c>ERR</c>.</param>
  /// <returns>Its class: a row of <see cref="Traps"/>, otherwise <c>other:&lt;error&gt;</c>.</returns>
  public static TrapClass Trap(int error) => Traps.TryGetValue(error, out var kind) ? new(kind) : new(TrapKind.Other, error.ToString(System.Globalization.CultureInfo.InvariantCulture));

  /// <summary>The row of a type named as <c>AS</c> writes it, in any case; <see langword="null"/> for a type the table has no row of.</summary>
  /// <param name="type">The type.</param>
  public static PowerBasicType? Type(string type) {
    ArgumentNullException.ThrowIfNull(type);
    return Types.FirstOrDefault(row => string.Equals(row.Type, type, StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Reads a canonical <c>DECLARE</c> line.</summary>
  /// <param name="line">The line.</param>
  /// <returns>The declaration.</returns>
  /// <exception cref="ArgumentException">The line is not canonical, or names a type the table has no row of; the message says what.</exception>
  public static PowerBasicDeclaration Parse(string line) {
    ArgumentNullException.ThrowIfNull(line);
    var match = DeclareLine().Match(line.Trim());
    if (!match.Success)
      throw new ArgumentException($"'{line.Trim()}' is no canonical DECLARE FUNCTION <name><suffix>(<params>) or DECLARE SUB <name>(<params>)", nameof(line));

    var name = match.Groups["name"].Value;
    var isFunction = string.Equals(match.Groups["kind"].Value, "FUNCTION", StringComparison.OrdinalIgnoreCase);
    var suffix = match.Groups["suffix"].Value;
    PowerBasicType? result = null;
    if (isFunction)
      result = Types.FirstOrDefault(row => row.Suffix == suffix) ?? throw new ArgumentException($"the FUNCTION '{name}' has no type suffix", nameof(line));
    else if (suffix.Length > 0)
      throw new ArgumentException($"the SUB '{name}' has the type suffix '{suffix}'", nameof(line));

    var list = match.Groups["parameters"].Value.Trim();
    var parameters = new List<PowerBasicParameter>();
    foreach (var text in list.Length == 0 ? [] : list.Split(',')) {
      var parameter = ParameterText().Match(text.Trim());
      if (!parameter.Success)
        throw new ArgumentException($"the parameter '{text.Trim()}' of '{name}' is no canonical [BYVAL] <id> AS <TYPE> or <id>() AS <TYPE>", nameof(line));

      var parameterName = parameter.Groups["name"].Value;
      var type = Type(parameter.Groups["type"].Value) ?? throw new ArgumentException($"the parameter '{parameterName}' of '{name}' has the type '{parameter.Groups["type"].Value}', which has no image type", nameof(line));
      var byValue = parameter.Groups["byval"].Success;
      var isArray = parameter.Groups["array"].Success;
      if (byValue && isArray)
        throw new ArgumentException($"the array parameter '{parameterName}' of '{name}' cannot be BYVAL", nameof(line));

      parameters.Add(new(parameterName, type, byValue, isArray));
    }

    return new(isFunction ? PowerBasicProcedure.Function : PowerBasicProcedure.Sub, name, result, parameters);
  }

  /// <summary>Finds the <c>DECLARE</c> line of an export in the sources and reads it.</summary>
  /// <param name="sources">The texts of the <c>.BAS</c> and <c>.BI</c> files.</param>
  /// <param name="export">The procedure's name, without a suffix; compared without regard to case, as PowerBASIC does.</param>
  /// <returns>The declaration.</returns>
  /// <exception cref="ArgumentException">No source declares the export, or its line is not canonical.</exception>
  public static PowerBasicDeclaration Find(IEnumerable<string> sources, string export) {
    ArgumentNullException.ThrowIfNull(sources);
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    foreach (var source in sources)
      foreach (var line in source.ReplaceLineEndings("\n").Split('\n'))
        if (DeclareOf().Match(line) is { Success: true } match && string.Equals(match.Groups["name"].Value, export, StringComparison.OrdinalIgnoreCase))
          return Parse(line);

    throw new ArgumentException($"no source has a DECLARE line of '{export}'", nameof(export));
  }

  /// <summary>
  /// Why a signature does not agree with a declaration, or <see langword="null"/> when it does: the same
  /// number of parameters, each with the image type of its row (a <c>seq</c> of it for an array); a
  /// <c>BYVAL</c> parameter <c>in</c>, any other <c>in</c> or <c>inout</c>; never <c>out</c> or an
  /// <c>opt</c>, which PowerBASIC has no form of; the result type of the function's suffix, none for a sub.
  /// </summary>
  /// <param name="declaration">The <c>DECLARE</c> line.</param>
  /// <param name="signature">The caller's signature.</param>
  /// <returns>The reason, naming the first parameter that does not agree.</returns>
  public static string? Disagreement(PowerBasicDeclaration declaration, CallSignature signature) {
    ArgumentNullException.ThrowIfNull(declaration);
    ArgumentNullException.ThrowIfNull(signature);
    var name = declaration.CallName;
    foreach (var parameter in signature.Parameters) {
      if (Optional(parameter.Type))
        return $"parameter '{parameter.Name}' has the type {parameter.Type}; PowerBASIC has no absent value";
      if (parameter.Mode == ParameterMode.Out)
        return $"parameter '{parameter.Name}' is out; PowerBASIC has no write-only parameter";
    }

    if (signature.Result is { } type && Optional(type))
      return $"the result has the type {type}; PowerBASIC has no absent value";
    if (signature.Parameters.Count != declaration.Parameters.Count)
      return $"the signature has {signature.Parameters.Count} parameter(s), the DECLARE line of '{name}' {declaration.Parameters.Count}";

    foreach (var (parameter, declared) in signature.Parameters.Zip(declaration.Parameters)) {
      if (!parameter.Type.Equals(declared.Image))
        return $"parameter '{parameter.Name}' is {parameter.Type} in the signature, and '{declared.Name}' of '{name}' is {Spelling(declared)}, which is {declared.Image}";
      if (declared.ByValue && parameter.Mode != ParameterMode.In)
        return $"parameter '{parameter.Name}' is inout, and '{declared.Name}' of '{name}' is BYVAL, which is in";
    }

    return (declaration.Result?.Image, signature.Result) switch {
      (null, null) => null,
      (null, { } result) => $"the result is {result} in the signature, and '{name}' is a SUB",
      ( { } declared, null) => $"the result is void in the signature, and '{name}' returns {declared}",
      ( { } declared, { } result) when !declared.Equals(result) => $"the result is {result} in the signature, and '{name}' returns {declared}",
      _ => null
    };
  }

  private static bool Optional(ImageType type) => type.Kind == ImageKind.Optional || type.Element is { } element && Optional(element) || type.Fields.Any(field => Optional(field.Type));

  private static string Spelling(PowerBasicParameter parameter) => (parameter.ByValue ? "BYVAL " : "") + (parameter.IsArray ? "() AS " : "AS ") + parameter.Type.Type;

  [GeneratedRegex(@"^DECLARE\s+(?<kind>FUNCTION|SUB)\s+(?<name>[A-Za-z][A-Za-z0-9_]*)(?<suffix>\?\?\?|\?\?|\?|%|&&|&|!|##|#|\$)?\s*\((?<parameters>[^()]*(?:\(\)[^()]*)*)\)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
  private static partial Regex DeclareLine();

  [GeneratedRegex(@"^\s*DECLARE\s+(?:FUNCTION|SUB)\s+(?<name>[A-Za-z][A-Za-z0-9_]*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
  private static partial Regex DeclareOf();

  [GeneratedRegex(@"^(?:(?<byval>BYVAL)\s+)?(?<name>[A-Za-z][A-Za-z0-9_]*)(?<array>\(\))?\s+AS\s+(?<type>[A-Za-z]+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
  private static partial Regex ParameterText();

}
