using System.Collections.Generic;
using Polypiler.Core.Frontends.Python.Model;

namespace Polypiler.Core.Frontends.Python.Typing;

/// <summary>
/// The methods that belong to exactly one of the kinds a variant holds (#2133): <c>None</c>, <c>bool</c> and
/// <c>int</c> as one family, <c>float</c>, <c>str</c>, <c>list</c> and <c>tuple</c>. A call of one of them on
/// a variant is a call on the value as that kind, or CPython's <c>AttributeError</c> for another. The names
/// are those of CPython 3.14's <c>dir()</c> of each type that no other of these types has.
/// </summary>
internal static class VariantMethods {

  private static readonly HashSet<string> _str = [
    "capitalize", "casefold", "center", "encode", "endswith", "expandtabs", "find", "format", "format_map", "isalnum",
    "isalpha", "isascii", "isdecimal", "isdigit", "isidentifier", "islower", "isnumeric", "isprintable", "isspace",
    "istitle", "isupper", "join", "ljust", "lower", "lstrip", "maketrans", "partition", "removeprefix", "removesuffix",
    "replace", "rfind", "rindex", "rjust", "rpartition", "rsplit", "rstrip", "split", "splitlines", "startswith", "strip",
    "swapcase", "title", "translate", "upper", "zfill"
  ];

  private static readonly HashSet<string> _int = ["bit_count", "bit_length", "to_bytes"];

  private static readonly HashSet<string> _float = ["hex"];

  /// <summary>The type whose method a name is, where one kind of a variant alone has it; <see langword="null"/> otherwise.</summary>
  public static PyType? Owner(string name)
    => _str.Contains(name) ? PyType.Str : _int.Contains(name) ? PyType.Int : _float.Contains(name) ? PyType.Float : null;

}
