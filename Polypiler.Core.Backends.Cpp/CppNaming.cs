using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>Maps IR names to idiomatic, collision-free ISO C++ identifiers, namespaces, file stems and string literals.</summary>
internal static class CppNaming {

  private static readonly HashSet<string> _reserved = new(StringComparer.Ordinal) {
    "alignas", "alignof", "and", "and_eq", "asm", "auto", "bitand", "bitor", "bool", "break",
    "case", "catch", "char", "char8_t", "char16_t", "char32_t", "class", "compl", "concept", "const",
    "consteval", "constexpr", "constinit", "const_cast", "continue", "co_await", "co_return", "co_yield",
    "decltype", "default", "delete", "do", "double", "dynamic_cast", "else", "enum", "explicit", "export",
    "extern", "false", "float", "for", "friend", "goto", "if", "inline", "int", "long", "mutable",
    "namespace", "new", "noexcept", "not", "not_eq", "nullptr", "operator", "or", "or_eq", "private",
    "protected", "public", "register", "reinterpret_cast", "requires", "return", "short", "signed",
    "sizeof", "static", "static_assert", "static_cast", "struct", "switch", "template", "this",
    "thread_local", "throw", "true", "try", "typedef", "typeid", "typename", "union", "unsigned",
    "using", "virtual", "void", "volatile", "wchar_t", "while", "xor", "xor_eq",
    "override", "final", "NULL", "EOF", "errno", "std", "main"
  };

  /// <summary>Converts an identifier to <c>snake_case</c>.</summary>
  public static string Snake(string name) {
    var text = new StringBuilder();
    for (var i = 0; i < name.Length; ++i) {
      var ch = name[i];
      if (char.IsAsciiLetterUpper(ch)) {
        var prev = i > 0 ? name[i - 1] : '\0';
        var next = i + 1 < name.Length ? name[i + 1] : '\0';
        if (i > 0 && (char.IsAsciiLetterLower(prev) || char.IsAsciiDigit(prev) || (char.IsAsciiLetterUpper(prev) && char.IsAsciiLetterLower(next))))
          text.Append('_');
        text.Append(char.ToLowerInvariant(ch));
      } else if (char.IsAsciiLetterOrDigit(ch)) {
        text.Append(ch);
      } else if (text.Length > 0 && text[^1] != '_') {
        text.Append('_');
      }
    }

    return text.ToString().Trim('_');
  }

  /// <summary>Converts an identifier to <c>PascalCase</c> for C++ types and enum values.</summary>
  public static string Pascal(string name) {
    var text = new StringBuilder();
    var cap = true;
    foreach (var ch in name) {
      if (char.IsAsciiLetterOrDigit(ch)) {
        text.Append(cap ? char.ToUpperInvariant(ch) : ch);
        cap = false;
      } else {
        cap = true;
      }
    }

    var result = text.ToString();
    if (result.Length == 0)
      return "Type";
    if (char.IsAsciiDigit(result[0]))
      result = "T" + result;
    return _reserved.Contains(result) ? result + "_" : result;
  }

  /// <summary>Maps an identifier to a safe <c>snake_case</c> C++ identifier.</summary>
  public static string Identifier(string name, string fallback = "v") {
    var snake = Snake(name.Replace("<", "_of_", StringComparison.Ordinal).Replace(",", "_and_", StringComparison.Ordinal));
    if (snake.Length == 0)
      snake = fallback;
    if (char.IsAsciiDigit(snake[0]))
      snake = "n_" + snake;
    return _reserved.Contains(snake) ? snake + "_" : snake;
  }

  /// <summary>Derives the file stem (without extension) from an IR module name.</summary>
  public static string FileStem(string moduleName) {
    var segments = moduleName.Replace("::", ".", StringComparison.Ordinal)
      .Split('.', StringSplitOptions.RemoveEmptyEntries);
    var last = segments.Length > 0 ? segments[^1] : moduleName;
    var stem = Snake(last);
    return stem.Length > 0 ? stem : "module";
  }

  /// <summary>
  /// Derives a valid C++17 nested namespace from an override or an IR module name. One derived from the module name
  /// does not begin with a name the C or POSIX library has in the global namespace (<see cref="CppLibraryNames"/>).
  /// </summary>
  public static string Namespace(string moduleName, string? overrideNamespace) {
    var isGiven = !string.IsNullOrWhiteSpace(overrideNamespace);
    var raw = isGiven ? overrideNamespace! : moduleName;
    var segments = raw.Replace("::", ".", StringComparison.Ordinal)
      .Split('.', StringSplitOptions.RemoveEmptyEntries)
      .Select(s => Snake(s))
      .Where(s => s.Length > 0)
      .Select(s => Identifier(s, "ns"))
      .ToArray();
    if (!isGiven && segments.Length > 0 && CppLibraryNames.Contains(segments[0]))
      segments[0] += "_";
    return segments.Length > 0 ? string.Join("::", segments) : "module_";
  }

  /// <summary>The names of the parameters of a list, each one its own: <c>f</c> and <c>F</c> are <c>f</c> and <c>f_2</c>.</summary>
  /// <param name="parameters">The parameters in their order.</param>
  public static IReadOnlyList<string> Parameters(IEnumerable<string> parameters) {
    var names = new List<string>();
    foreach (var parameter in parameters)
      names.Add(Free(Identifier(parameter, "p"), names.Contains));
    return names;
  }

  /// <summary>Returns <paramref name="name"/> or <c>name_2</c>, <c>name_3</c>, … until <paramref name="taken"/> is false.</summary>
  public static string Free(string name, Func<string, bool> taken) {
    if (!taken(name))
      return name;

    for (var suffix = 2; ; ++suffix) {
      var candidate = name + "_" + suffix.ToString(CultureInfo.InvariantCulture);
      if (!taken(candidate))
        return candidate;
    }
  }

  /// <summary>The C++ type of a string: a unit of UTF-16 in each element, whose type is <c>char</c> where every unit is a byte.</summary>
  /// <param name="isWide">Whether a unit may be above U+00FF (<see cref="CppTextUnits"/>).</param>
  public static string TextType(bool isWide) => isWide ? "std::u16string" : "std::string";

  /// <summary>Formats a C++ literal of the type of a string preserving embedded NULs and every unit.</summary>
  /// <param name="value">The text.</param>
  /// <param name="isWide">Whether it is a <c>std::u16string</c>.</param>
  public static string StringLiteral(string value, bool isWide = false)
    => HasNul(value) ? $"{TextType(isWide)}({Quoted(value, isWide)}, {value.Length.ToString(CultureInfo.InvariantCulture)})" : $"{TextType(isWide)}({Quoted(value, isWide)})";

  /// <summary>A text where a <c>std::string</c> is expected: the literal, or a <c>std::string</c> with its length where a NUL would end it (#3464).</summary>
  /// <param name="value">The text.</param>
  /// <param name="isWide">Whether the string is a <c>std::u16string</c>.</param>
  public static string Literal(string value, bool isWide = false) => HasNul(value) ? StringLiteral(value, isWide) : Quoted(value, isWide);

  private static bool HasNul(string value) => value.Contains('\0', StringComparison.Ordinal);

  private static string Quoted(string value, bool isWide) {
    var sb = new StringBuilder(isWide ? "u\"" : "\"");

    for (var at = 0; at < value.Length; ++at) {
      var ch = value[at];
      switch (ch) {
        case '\\': sb.Append("\\\\"); break;
        case '"': sb.Append("\\\""); break;
        case '\n': sb.Append("\\n"); break;
        case '\r': sb.Append("\\r"); break;
        case '\t': sb.Append("\\t"); break;
        default:
          if (ch >= 0x20 && ch <= 0x7E) {
            sb.Append(ch);
          } else if (ch > CppTextUnits.Largest) {
            at += AppendWide(sb, value, at);
          } else {
            var b = (int)ch;
            sb.Append('\\');
            sb.Append((char)('0' + ((b >> 6) & 7)));
            sb.Append((char)('0' + ((b >> 3) & 7)));
            sb.Append((char)('0' + (b & 7)));
          }
          break;
      }
    }

    return sb.Append('"').ToString();
  }

  /// <summary>Appends a unit above U+00FF: by the name of its character, or by its number where half of a surrogate pair stands alone.</summary>
  /// <returns>How many units more than one are written.</returns>
  private static int AppendWide(StringBuilder text, string value, int at) {
    if (char.IsSurrogatePair(value, at)) {
      text.Append(CultureInfo.InvariantCulture, $"\\U{char.ConvertToUtf32(value, at):X8}");
      return 1;
    }

    if (!char.IsSurrogate(value[at])) {
      text.Append(CultureInfo.InvariantCulture, $"\\u{(int)value[at]:X4}");
      return 0;
    }

    // The number ends where no digit follows: a digit of the text starts a literal of its own.
    text.Append(CultureInfo.InvariantCulture, $"\\x{(int)value[at]:X4}");
    if (at + 1 < value.Length && char.IsAsciiHexDigit(value[at + 1]))
      text.Append("\" u\"");
    return 0;
  }

}
