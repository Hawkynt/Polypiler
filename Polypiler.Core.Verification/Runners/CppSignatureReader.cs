using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>How the driver holds an argument or a result of one of the C++ types the runner transports.</summary>
public enum CppShape {

  /// <summary>A scalar: <c>bool</c>, a character, an integer or a floating-point type.</summary>
  Scalar,

  /// <summary><c>std::vector&lt;T&gt;</c>.</summary>
  Vector,

  /// <summary><c>std::array&lt;T, N&gt;</c>.</summary>
  Array,

  /// <summary><c>std::span&lt;T&gt;</c> or <c>std::span&lt;const T&gt;</c>, backed by a vector the driver owns.</summary>
  Span,

  /// <summary><c>std::string</c>.</summary>
  String,

  /// <summary><c>std::string_view</c>, backed by a string the driver owns.</summary>
  StringView

}

/// <summary>One parameter or the result of a C++ function as the runner transports it.</summary>
/// <param name="Spelling">The type as the declaration spells it, such as <c>const std::vector&lt;int&gt; &amp;</c>.</param>
/// <param name="Shape">How the driver holds the value.</param>
/// <param name="Value">The type of the value the driver holds, without reference and top-level <c>const</c>, such as <c>std::vector&lt;int&gt;</c>.</param>
/// <param name="Element">The scalar C++ type of a sequence's elements, or of a scalar itself.</param>
/// <param name="Image">The image type.</param>
/// <param name="Modes">The parameter modes the type allows, the default first.</param>
/// <param name="Count">The element count of a <c>std::array</c>, else 0.</param>
public sealed record CppType(string Spelling, CppShape Shape, string Value, string Element, ImageType Image, IReadOnlyList<ParameterMode> Modes, int Count = 0);

/// <summary>The declaration of the exported function: its parameters by name and type, and its result (<see langword="null"/> for <c>void</c>).</summary>
/// <param name="Export">The qualified name, such as <c>kernels::rotl32</c>.</param>
/// <param name="Parameters">The parameters in order.</param>
/// <param name="Result">The result, or <see langword="null"/> for <c>void</c>.</param>
public sealed record CppDeclaration(string Export, IReadOnlyList<(string Name, CppType Type)> Parameters, CppType? Result) {

  /// <summary>The signature the declaration gives: every parameter in its default mode.</summary>
  public CallSignature Signature => new([.. this.Parameters.Select(parameter => new CallParameter(parameter.Name, parameter.Type.Image, parameter.Type.Modes[0]))], this.Result?.Image);

}

/// <summary>Why a request does not fit the declaration of the export: the cause of <c>PLY1498</c>.</summary>
/// <param name="message">What does not fit.</param>
public sealed class CppSignatureException(string message) : ArgumentException(message);

/// <summary>
/// Reads the declaration of the exported C++ function and the signature it gives (#412). The
/// declaration comes from <c>clang</c> itself, not from reading the sources: a probe translation unit
/// (<see cref="ProbeSource"/>) includes the sources and takes the export's address into a variable,
/// and <c>clang -fsyntax-only -Xclang -ast-dump=json -Xclang -ast-dump-filter=polypiler_probe_export</c>
/// dumps the variable's type, the function's type as it is declared (<see cref="Read"/>). An export
/// that is not declared, or is overloaded, does not compile there. Parameter names are not part of a
/// type; they come from the declaration in the source text, and are <c>p0</c>, <c>p1</c>, … where it
/// cannot be found. The types map to images by the table of the issue (<see cref="TypeOf"/>); every
/// other type has no image.
/// </summary>
public static partial class CppSignatureReader {

  /// <summary>The name of the probe's variable, which the AST dump is filtered by.</summary>
  public const string ProbeVariable = "polypiler_probe_export";

  /// <summary>The file name of the probe translation unit.</summary>
  public const string ProbeFile = "polypiler_probe.cpp";

  private static readonly Dictionary<string, (int Width, bool Signed)> _integers = new(StringComparer.Ordinal) {
    ["signed char"] = (1, true), ["unsigned char"] = (1, false),
    ["short"] = (2, true), ["short int"] = (2, true), ["signed short"] = (2, true), ["signed short int"] = (2, true),
    ["unsigned short"] = (2, false), ["unsigned short int"] = (2, false),
    ["int"] = (4, true), ["signed"] = (4, true), ["signed int"] = (4, true),
    ["unsigned"] = (4, false), ["unsigned int"] = (4, false),
    ["long long"] = (8, true), ["long long int"] = (8, true), ["signed long long"] = (8, true), ["signed long long int"] = (8, true),
    ["unsigned long long"] = (8, false), ["unsigned long long int"] = (8, false),
    ["char8_t"] = (1, false), ["char32_t"] = (4, false),
    ["int8_t"] = (1, true), ["int16_t"] = (2, true), ["int32_t"] = (4, true), ["int64_t"] = (8, true),
    ["uint8_t"] = (1, false), ["uint16_t"] = (2, false), ["uint32_t"] = (4, false), ["uint64_t"] = (8, false)
  };

  private static readonly string[] _keywords = ["const", "volatile", "unsigned", "signed", "short", "long", "int", "char", "bool", "float", "double", "void", "auto", "struct", "class", "enum", "typename"];

  /// <summary>
  /// The probe translation unit: every source included, then the export's address taken into
  /// <see cref="ProbeVariable"/>. A <c>main</c> of a source is renamed, so that it does not clash.
  /// </summary>
  /// <param name="sources">The sources' names relative to the unit.</param>
  /// <param name="export">The qualified name of the export.</param>
  /// <returns>The source of the probe.</returns>
  /// <exception cref="CppSignatureException">The export is no qualified identifier.</exception>
  public static string ProbeSource(IEnumerable<string> sources, string export) {
    ArgumentNullException.ThrowIfNull(sources);
    CheckExport(export);
    var text = new StringBuilder("#define main polypiler_source_main\n");
    foreach (var source in sources)
      text.Append("#include \"").Append(source).Append("\"\n");

    return text.Append("#undef main\nstatic auto* const ").Append(ProbeVariable).Append(" = &::").Append(export).Append(";\n").ToString();
  }

  /// <summary>Whether the export is a qualified identifier: <c>name</c> or <c>ns::name</c>.</summary>
  /// <param name="export">The export.</param>
  /// <exception cref="CppSignatureException">It is not.</exception>
  public static void CheckExport(string export) {
    ArgumentNullException.ThrowIfNull(export);
    if (!QualifiedName().IsMatch(export))
      throw new CppSignatureException($"'{export}' is not the qualified name of a function");
  }

  /// <summary>
  /// The reason the probe did not compile, from <c>clang</c>'s errors: the export is not declared, is
  /// overloaded or is no function; <see langword="null"/> when the errors are about something else,
  /// such as a source that does not compile.
  /// </summary>
  /// <param name="export">The export.</param>
  /// <param name="errors">What <c>clang</c> printed.</param>
  /// <returns>The reason, or <see langword="null"/>.</returns>
  public static string? ProbeFailure(string export, string errors) {
    ArgumentNullException.ThrowIfNull(errors);
    var probe = errors.Split('\n').Where(line => line.StartsWith(ProbeFile + ":", StringComparison.Ordinal) && line.Contains(" error: ", StringComparison.Ordinal)).ToList();
    if (probe.Count == 0)
      return null;

    var first = probe[0];
    if (first.Contains("overloaded function", StringComparison.Ordinal))
      return $"'{export}' is overloaded in the sources";
    if (first.Contains("undeclared identifier", StringComparison.Ordinal) || first.Contains("no member named", StringComparison.Ordinal) || first.Contains("no type named", StringComparison.Ordinal) || first.Contains("has not been declared", StringComparison.Ordinal))
      return $"'{export}' is not declared in the sources";

    return $"'{export}' is no function the runner can call: {first[(first.IndexOf(" error: ", StringComparison.Ordinal) + 8)..].Trim()}";
  }

  /// <summary>
  /// The declaration of the export from the AST dump of the probe and the sources' text: the function
  /// type of <see cref="ProbeVariable"/>, its parameter types and result mapped by <see cref="TypeOf"/>.
  /// </summary>
  /// <param name="astJson">What <c>clang -Xclang -ast-dump=json -Xclang -ast-dump-filter=polypiler_probe_export</c> printed for the probe.</param>
  /// <param name="export">The qualified name of the export.</param>
  /// <param name="sources">The sources' text, where the parameter names are looked up.</param>
  /// <param name="charSigned">Whether a plain <c>char</c> is signed.</param>
  /// <returns>The declaration.</returns>
  /// <exception cref="CppSignatureException">The dump has no function type, or a type has no image.</exception>
  public static CppDeclaration Read(string astJson, string export, IEnumerable<string> sources, bool charSigned) {
    ArgumentNullException.ThrowIfNull(astJson);
    ArgumentNullException.ThrowIfNull(sources);
    CheckExport(export);
    var type = FunctionTypeOf(astJson) ?? throw new CppSignatureException($"the AST dump of the probe of '{export}' has no function type");
    var (result, parameters) = Split(type) ?? throw new CppSignatureException($"'{export}' has the type '{type}', which is no function the runner can call");
    var names = NamesOf(sources, export[(export.LastIndexOf(':') + 1)..], parameters.Count);
    var typed = new List<(string, CppType)>();
    for (var index = 0; index < parameters.Count; ++index)
      typed.Add((names[index], TypeOf(parameters[index], charSigned, false) ?? throw new CppSignatureException($"the parameter '{names[index]}' of '{export}' has the type '{parameters[index]}', which has no image")));

    var resultType = result == "void" ? null : TypeOf(result, charSigned, true) ?? throw new CppSignatureException($"the result of '{export}' has the type '{result}', which has no image");
    return new(export, typed, resultType);
  }

  /// <summary>
  /// Checks that a signature fits the declaration: the same parameter count, and per parameter and
  /// result the image type of the declaration and a mode its type allows.
  /// </summary>
  /// <param name="signature">The signature the caller passes.</param>
  /// <param name="declaration">The declaration.</param>
  /// <exception cref="CppSignatureException">It does not fit; the message names the first difference.</exception>
  public static void Check(CallSignature signature, CppDeclaration declaration) {
    ArgumentNullException.ThrowIfNull(signature);
    ArgumentNullException.ThrowIfNull(declaration);
    var name = declaration.Export;
    if (signature.Parameters.Count != declaration.Parameters.Count)
      throw new CppSignatureException($"the signature {signature} has {signature.Parameters.Count} parameter(s), '{name}' declares {declaration.Parameters.Count}: {declaration.Signature}");

    for (var index = 0; index < signature.Parameters.Count; ++index) {
      var parameter = signature.Parameters[index];
      var (declared, type) = declaration.Parameters[index];
      if (!parameter.Type.Equals(type.Image))
        throw new CppSignatureException($"parameter {index + 1} ('{declared}') of '{name}' is '{type.Spelling}', whose image is {type.Image}, not {parameter.Type}");
      if (!type.Modes.Contains(parameter.Mode))
        throw new CppSignatureException($"parameter {index + 1} ('{declared}') of '{name}' is '{type.Spelling}', which allows the modes {string.Join(", ", type.Modes.Select(Spelling))}, not {Spelling(parameter.Mode)}");
    }

    if (!Equals(signature.Result, declaration.Result?.Image))
      throw new CppSignatureException($"the result of '{name}' is '{declaration.Result?.Spelling ?? "void"}', whose image is {declaration.Result?.Image.ToString() ?? "void"}, not {signature.Result?.ToString() ?? "void"}");
  }

  /// <summary>
  /// The C++ type of a parameter or result as the runner transports it, or <see langword="null"/> when
  /// it has no image: raw pointers, rvalue references, class types other than the listed ones,
  /// <c>std::optional</c>, nested sequences, a reference result.
  /// </summary>
  /// <param name="spelling">The type as the declaration spells it.</param>
  /// <param name="charSigned">Whether a plain <c>char</c> is signed.</param>
  /// <param name="result">Whether the type is a result: a result is never a reference.</param>
  /// <returns>The type, or <see langword="null"/>.</returns>
  public static CppType? TypeOf(string spelling, bool charSigned, bool result) {
    ArgumentNullException.ThrowIfNull(spelling);
    var text = Normalize(spelling);
    if (text.EndsWith("&&", StringComparison.Ordinal) || text.Contains('*', StringComparison.Ordinal))
      return null;

    var reference = text.EndsWith('&');
    if (reference && result)
      return null;

    var core = reference ? text[..^1].TrimEnd() : text;
    var constant = false;
    if (core.StartsWith("const ", StringComparison.Ordinal)) {
      constant = true;
      core = core[6..];
    } else if (core.EndsWith(" const", StringComparison.Ordinal)) {
      constant = true;
      core = core[..^6];
    }

    var value = ValueOf(core, charSigned);
    if (value is null)
      return null;

    var (shape, element, image, count, mutableSpan) = value.Value;
    ParameterMode[] modes = reference && !constant ? [ParameterMode.InOut, ParameterMode.Out, ParameterMode.In]
      : shape == CppShape.Span && mutableSpan ? [ParameterMode.InOut, ParameterMode.In]
      : [ParameterMode.In];
    return new(spelling.Trim(), shape, core, element, image, modes, count);
  }

  /// <summary>The value type's shape, scalar element, image and array count; <see langword="null"/> where it has no image.</summary>
  private static (CppShape Shape, string Element, ImageType Image, int Count, bool MutableSpan)? ValueOf(string core, bool charSigned) {
    if (Scalar(core, charSigned) is { } scalar)
      return (CppShape.Scalar, core, scalar, 0, false);

    if (core is "std::string" or "std::basic_string<char>")
      return (CppShape.String, "char", ImageType.Bytes, 0, false);
    if (core is "std::string_view" or "std::basic_string_view<char>")
      return (CppShape.StringView, "char", ImageType.Bytes, 0, false);

    var template = Template().Match(core);
    if (!template.Success)
      return null;

    var arguments = SplitTopLevel(template.Groups["arguments"].Value);
    var name = template.Groups["name"].Value;
    switch (name) {
      case "std::vector" when arguments.Count == 1 && Scalar(arguments[0], charSigned) is { } element:
        return (CppShape.Vector, arguments[0], ImageType.Seq(element), 0, false);
      case "std::array" when arguments.Count == 2 && Scalar(arguments[0], charSigned) is { } element
        && int.TryParse(arguments[1].TrimEnd('u', 'U', 'l', 'L'), NumberStyles.None, CultureInfo.InvariantCulture, out var count):
        return (CppShape.Array, arguments[0], ImageType.Seq(element), count, false);
      case "std::span" when arguments.Count == 1: {
        var constElement = arguments[0].StartsWith("const ", StringComparison.Ordinal);
        var bare = constElement ? arguments[0][6..].Trim() : arguments[0];
        return Scalar(bare, charSigned) is { } spanned ? (CppShape.Span, bare, ImageType.Seq(spanned), 0, !constElement) : null;
      }
      default:
        return null;
    }
  }

  /// <summary>The image of a scalar C++ type, or <see langword="null"/>.</summary>
  private static ImageType? Scalar(string type, bool charSigned) {
    var bare = type.StartsWith("std::", StringComparison.Ordinal) && type.EndsWith("_t", StringComparison.Ordinal) ? type[5..] : type;
    if (bare is "long" or "long int" or "signed long" or "signed long int" or "unsigned long" or "unsigned long int")
      return Integer(OperatingSystem.IsWindows() ? 4 : 8, !bare.StartsWith("unsigned", StringComparison.Ordinal));
    if (bare is "size_t")
      return Integer(IntPtr.Size, false);
    if (bare is "ptrdiff_t")
      return Integer(IntPtr.Size, true);
    if (_integers.TryGetValue(bare, out var integer) && (bare == type || bare.EndsWith("_t", StringComparison.Ordinal)))
      return Integer(integer.Width, integer.Signed);

    return type switch {
      "bool" => ImageType.Bool,
      "char" => charSigned ? ImageType.I8 : ImageType.U8,
      "char16_t" => ImageType.Char16,
      "float" => ImageType.F32,
      "double" => ImageType.F64,
      _ => null
    };

    static ImageType Integer(int width, bool signed) => (width, signed) switch {
      (1, true) => ImageType.I8,
      (1, false) => ImageType.U8,
      (2, true) => ImageType.I16,
      (2, false) => ImageType.U16,
      (4, true) => ImageType.I32,
      (4, false) => ImageType.U32,
      (_, true) => ImageType.I64,
      _ => ImageType.U64
    };
  }

  /// <summary>The function type of <see cref="ProbeVariable"/> in the dump: its declared type without the pointer.</summary>
  private static string? FunctionTypeOf(string astJson) {
    var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(astJson), new JsonReaderOptions { AllowMultipleValues = true, CommentHandling = JsonCommentHandling.Skip });
    try {
      while (reader.Read()) {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == ProbeVariable
            && root.TryGetProperty("type", out var type) && type.TryGetProperty("qualType", out var qualType) && qualType.GetString() is { } text)
          return text;
      }
    } catch (JsonException) {
      return null;
    }

    return null;
  }

  /// <summary>The result and parameter types of <c>R (*const)(P1, P2)</c>; <see langword="null"/> for any other type.</summary>
  private static (string Result, IReadOnlyList<string> Parameters)? Split(string type) {
    var marker = type.IndexOf("(*const)(", StringComparison.Ordinal);
    if (type.EndsWith(" noexcept", StringComparison.Ordinal))
      type = type[..^9];
    if (marker < 0 || !type.EndsWith(')'))
      return null;

    var parameters = type[(marker + 9)..^1];
    var list = parameters.Trim() is "" or "void" ? [] : SplitTopLevel(parameters);
    return list.Any(parameter => parameter == "...") ? null : (type[..marker].Trim(), list);
  }

  /// <summary>Splits at the commas outside angle brackets and parentheses.</summary>
  private static List<string> SplitTopLevel(string text) {
    var parts = new List<string>();
    var depth = 0;
    var start = 0;
    for (var index = 0; index < text.Length; ++index)
      switch (text[index]) {
        case '<' or '(' or '[':
          ++depth;
          break;
        case '>' or ')' or ']':
          --depth;
          break;
        case ',' when depth == 0:
          parts.Add(text[start..index].Trim());
          start = index + 1;
          break;
      }

    parts.Add(text[start..].Trim());
    return parts;
  }

  /// <summary>Single spaces, none inside angle brackets' edges, <c>&amp;</c> attached to its type.</summary>
  private static string Normalize(string spelling) {
    var text = Whitespace().Replace(spelling.Trim(), " ");
    text = text.Replace(" &", "&", StringComparison.Ordinal).Replace("< ", "<", StringComparison.Ordinal).Replace(" >", ">", StringComparison.Ordinal);
    return text;
  }

  /// <summary>
  /// The parameter names of the first declaration of the function in the sources with as many
  /// parameters: the last identifier of each parameter that is not part of its type; <c>p&lt;index&gt;</c>
  /// where a parameter has no name or no declaration is found.
  /// </summary>
  internal static IReadOnlyList<string> NamesOf(IEnumerable<string> sources, string name, int count) {
    var fallback = Enumerable.Range(0, count).Select(index => "p" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
    if (count == 0)
      return fallback;

    foreach (var source in sources) {
      foreach (Match match in new Regex(@"(?<![\w.>])" + Regex.Escape(name) + @"\s*\(", RegexOptions.CultureInvariant).Matches(source)) {
        if (!Declares(source, match.Index))
          continue;

        var close = Closing(source, match.Index + match.Length - 1);
        if (close < 0)
          continue;

        var parameters = SplitTopLevel(source[(match.Index + match.Length)..close]);
        if (parameters.Count != count)
          continue;

        return [.. parameters.Select((parameter, index) => NameOf(parameter) ?? fallback[index])];
      }
    }

    return fallback;
  }

  /// <summary>Whether the name at the index follows a type, as a declaration's name does, rather than an operator, a keyword such as <c>return</c> or the start of a statement.</summary>
  private static bool Declares(string source, int index) {
    var before = source[..index].TrimEnd();
    while (before.EndsWith("::", StringComparison.Ordinal)) {
      before = before[..^2].TrimEnd();
      before = before[..^IdentifierAtEnd(before).Length].TrimEnd();
    }

    if (before.Length == 0)
      return false;

    var last = before[^1];
    if (last is '>' or '&' or '*')
      return true;
    if (!char.IsLetterOrDigit(last) && last != '_')
      return false;

    var word = IdentifierAtEnd(before);
    return word is not ("return" or "else" or "case" or "throw" or "new" or "delete" or "co_return" or "co_yield" or "sizeof" or "decltype" or "typeid");
  }

  private static string IdentifierAtEnd(string text) {
    var start = text.Length;
    while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
      --start;

    return text[start..];
  }

  private static int Closing(string source, int open) {
    var depth = 0;
    for (var index = open; index < source.Length; ++index)
      if (source[index] == '(')
        ++depth;
      else if (source[index] == ')' && --depth == 0)
        return index;

    return -1;
  }

  /// <summary>The name of a parameter declaration, without a default argument, or <see langword="null"/> where it has none.</summary>
  private static string? NameOf(string parameter) {
    var text = parameter.Split('=')[0].Trim();
    var name = IdentifierAtEnd(text);
    if (name.Length == 0 || char.IsDigit(name[0]) || _keywords.Contains(name))
      return null;

    var type = text[..^name.Length].TrimEnd();
    if (type.Length == 0 || type.EndsWith("::", StringComparison.Ordinal))
      return null;

    return name;
  }

  private static string Spelling(ParameterMode mode) => mode switch {
    ParameterMode.In => "in",
    ParameterMode.InOut => "inout",
    _ => "out"
  };

  [GeneratedRegex(@"^(?:[A-Za-z_]\w*::)*[A-Za-z_]\w*$", RegexOptions.CultureInvariant)]
  private static partial Regex QualifiedName();

  [GeneratedRegex(@"^(?<name>[\w:]+)<(?<arguments>.*)>$", RegexOptions.CultureInvariant)]
  private static partial Regex Template();

  [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
  private static partial Regex Whitespace();

}
