using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Typing;

/// <summary>
/// The arguments of a call of <c>open()</c> (#1761) by the parameters of
/// <c>open(file, mode='r', buffering=-1, encoding=None, errors=None, newline=None, closefd=True, opener=None)</c>,
/// positional or by keyword; <see cref="Other"/> holds the parameters beyond the import's subset by name.
/// </summary>
internal sealed record OpenArguments(PyNode? File, PyNode? Mode, PyNode? Encoding, PyNode? Newline, IReadOnlyList<string> Other);

/// <summary>What the import knows of <c>open()</c>, the file objects and the OS exceptions (#1761).</summary>
internal static class Files {

  private static readonly string[] _parameters = ["file", "mode", "buffering", "encoding", "errors", "newline", "closefd", "opener"];

  /// <summary>The arguments of a call of <c>open()</c>.</summary>
  public static OpenArguments Arguments(PyNode call) {
    var given = new Dictionary<string, PyNode>();
    var positional = call.Nodes("args");
    for (var index = 0; index < positional.Count; ++index)
      given[index < _parameters.Length ? _parameters[index] : "*"] = positional[index];

    foreach (var keyword in call.Nodes("keywords"))
      given[keyword.Text("arg")!] = keyword.Node("value")!;

    return new(given.GetValueOrDefault("file"), given.GetValueOrDefault("mode"), given.GetValueOrDefault("encoding"), given.GetValueOrDefault("newline"),
      [.. given.Keys.Where(name => name is not ("file" or "mode" or "encoding" or "newline"))]);
  }

  /// <summary>The text of a constant <c>str</c>, or <see langword="null"/>.</summary>
  public static string? Text(PyNode? node) => node is { Kind: "Constant", ConstantKind: "str" } ? Constants.Text(node) : null;

  /// <summary>Whether a node is the constant <c>None</c>.</summary>
  public static bool IsNone(PyNode? node) => node is { Kind: "Constant", ConstantKind: "none" };

  /// <summary>Whether a call of <c>open()</c> opens a binary file: its mode is a constant with a <c>b</c>.</summary>
  public static bool IsBinary(PyNode call) => Text(Arguments(call).Mode) is { } mode && mode.Contains('b');

  /// <summary>
  /// A mode as CPython's <c>open()</c> reads it: one of <c>r w a x</c>, at most one of <c>b t</c>, each
  /// letter once; <see langword="null"/> for a mode CPython refuses with <c>ValueError</c>. A <c>+</c>,
  /// which reads and writes, is <see cref="Updating"/>.
  /// </summary>
  public static (IrHostMode Mode, bool Binary, bool Updating)? Mode(string mode) {
    if (mode.Distinct().Count() != mode.Length || mode.Any(letter => !"rwaxbt+".Contains(letter)) || mode.Count(letter => "rwax".Contains(letter)) != 1
        || (mode.Contains('b') && mode.Contains('t')))
      return null;

    var how = mode.Contains('w') ? IrHostMode.Write : mode.Contains('a') ? IrHostMode.Append : mode.Contains('x') ? IrHostMode.Exclusive : IrHostMode.Read;
    return (how, mode.Contains('b'), mode.Contains('+'));
  }

  /// <summary>
  /// The encoding a name stands for, normalised as CPython's codec registry normalises it (case, and
  /// <c>-</c> or a space for <c>_</c>) and looked up among the aliases <c>encodings.aliases</c> gives the
  /// five encodings of the IR; <see langword="null"/> for any other name.
  /// </summary>
  public static IrTextEncoding? Encoding(string name) => name.ToLowerInvariant().Replace('-', '_').Replace(' ', '_') switch {
    "utf_8" or "utf8" or "u8" or "utf" or "utf8_ucs2" or "utf8_ucs4" or "cp65001" => IrTextEncoding.Utf8,
    "utf_8_sig" => IrTextEncoding.Utf8Sig,
    "latin_1" or "latin1" or "latin" or "l1" or "iso_8859_1" or "iso8859_1" or "8859" or "cp819" or "iso_ir_100" or "csisolatin1" or "ibm819" => IrTextEncoding.Latin1,
    "ascii" or "us_ascii" or "646" or "us" or "ansi_x3.4_1968" or "ansi_x3_4_1968" or "ansi_x3.4_1986" or "cp367" or "csascii" or "ibm367" or "iso646_us"
      or "iso_646.irv_1991" or "iso_ir_6" => IrTextEncoding.Ascii,
    "utf_16" or "utf16" or "u16" => IrTextEncoding.Utf16,
    _ => null
  };

  /// <summary>
  /// Whether a name is one of the other codecs CPython has - code pages, ISO 8859 parts, UTF-32, the
  /// East Asian encodings - which the import refuses, where any other unknown name raises <c>LookupError</c>
  /// as CPython raises it. A hypothesis by families rather than CPython's full list of codecs.
  /// </summary>
  public static bool IsOtherCodec(string name) {
    var key = name.ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
    return key.StartsWith("cp") || key.StartsWith("iso8859") || key.StartsWith("iso_8859") || key.StartsWith("utf_32") || key.StartsWith("utf32")
      || key.StartsWith("utf_16_") || key.StartsWith("utf_7") || key.StartsWith("latin_") || key.StartsWith("mac") || key.StartsWith("koi8")
      || key.StartsWith("big5") || key.StartsWith("gb") || key.StartsWith("euc") || key.StartsWith("shift_jis") || key.StartsWith("windows_")
      || key is "hz" or "johab" or "ptcp154" or "tis_620" or "charmap" or "idna" or "punycode" or "raw_unicode_escape" or "unicode_escape" or "palmos" or "hp_roman8" or "kz1048";
  }

  /// <summary>A newline argument: <c>None</c>, <c>''</c>, <c>'\n'</c>, <c>'\r\n'</c>, <c>'\r'</c>; <see langword="null"/> for any other str, which CPython refuses with <c>ValueError</c>.</summary>
  public static IrNewline? Newline(string? newline) => newline switch {
    null => IrNewline.Universal,
    "" => IrNewline.Untranslated,
    "\n" => IrNewline.Lf,
    "\r\n" => IrNewline.Crlf,
    "\r" => IrNewline.Cr,
    _ => null
  };

  /// <summary>The methods of a file object the import knows.</summary>
  public static readonly IReadOnlySet<string> Methods = new HashSet<string> { "read", "readline", "readlines", "write", "close", "__enter__", "__exit__" };

  /// <summary>The type of what a method of a file object returns.</summary>
  public static PyType MethodResult(PyType file, string name) => name switch {
    "read" or "readline" => file.Element!,
    "readlines" => PyType.List(file.Element!),
    "write" => PyType.Int,
    "close" => PyType.None,
    "__enter__" => file,
    "__exit__" => PyType.Bool,
    _ => PyType.Unknown
  };

  /// <summary>Whether a type is an OS exception: a class of the built-ins over the IR's error of the host.</summary>
  public static bool IsOsError(PyType type) => type is { Kind: PyKind.Object, Class: { Kind: ClassKind.BuiltinException } error } && error.Ir == IrExceptionClass.IoError;

  /// <summary>The type of <c>errno</c>, <c>filename</c> and <c>strerror</c> of an OS exception; <see langword="null"/> for any other attribute or value.</summary>
  public static PyType? OsErrorAttribute(PyType type, string name)
    => !IsOsError(type) ? null : name switch {
      "errno" => PyType.Int,
      "filename" or "strerror" => PyType.Str,
      _ => null
    };

}
