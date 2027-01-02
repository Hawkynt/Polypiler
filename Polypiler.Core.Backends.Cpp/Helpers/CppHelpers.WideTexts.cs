using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Backends.Cpp;

internal static partial class CppHelpers {

  /// <summary>The helpers that take or give strings of the module; those that write or read numbers keep to <c>std::string</c>.</summary>
  private static readonly HashSet<string> _textHelpers = new(StringComparer.Ordinal) {
    StrCodeUnitAt, StrFromCodeUnits, StrOfCodeUnits, StrToCodeUnits, StrRepeat, StrSubstring, StrView, StrCompare, StrIndexOf, StrLastIndexOf, UnitIndexOf, UnitLastIndexOf,
    StrStartsWith, StrEndsWith, StrReplaceAll, StrReplaceFirst, StrSplit, StrJoin, StrTrim, StrPad, AllUnits, AnyUnit, RegexTest, GenericCompare
  };

  /// <summary>
  /// What differs between a helper for <c>std::string</c> and the one for <c>std::u16string</c> (#4078), in the
  /// order it is replaced: a <c>char</c> is read as an unsigned byte and written cut to one, a <c>char16_t</c> is
  /// its unit. The classes of a regular expression are sets of bytes there and ranges of units here.
  /// </summary>
  private static readonly (string Bytes, string Units)[] _wideForms = [
    ("std::string", "std::u16string"),
    ("static_cast<std::uint16_t>(static_cast<unsigned char>(s[static_cast<std::size_t>(index)]))", "static_cast<std::uint16_t>(s[static_cast<std::size_t>(index)])"),
    ("static_cast<char>(units[static_cast<std::size_t>(start + i)] & 0xFFu)", "static_cast<char16_t>(units[static_cast<std::size_t>(start + i)])"),
    ("static_cast<char>(unit & 0xFFu)", "static_cast<char16_t>(unit)"),
    ("static_cast<std::uint16_t>(static_cast<unsigned char>(c))", "static_cast<std::uint16_t>(c)"),
    ("char unit,", "char16_t unit,"),
    ("for (char c : s)", "for (char16_t c : s)"),
    ("using PlyUnitSet = std::array<std::uint64_t, 4>;", "struct PlyUnitRange {\n  char16_t low;\n  char16_t high;\n};"),
    ("template <std::size_t Count, std::size_t Sets>", "template <std::size_t Count, std::size_t Ranges>"),
    ("std::array<PlyUnitSet, Sets>", "std::array<PlyUnitRange, Ranges>"),
    ("if constexpr (Sets > 0)", "if constexpr (Ranges > 0)"),
    ("""
                    const auto unit = static_cast<unsigned char>(text[at]);
                    if (((units[op.first][unit >> 6] >> (unit & 63)) & 1) != 0)
                      next[moved++] = state + 1;
      """, """
                    const auto in_range = [unit = text[at]](const PlyUnitRange& range) { return unit >= range.low && unit <= range.high; };
                    if (std::any_of(units.begin() + op.first, units.begin() + op.second, in_range))
                      next[moved++] = state + 1;
      """)
  ];

  /// <summary>The definition of a helper for a module whose strings are <c>std::u16string</c>.</summary>
  private static HelperSpec Wide(string name, HelperSpec narrow) => name == CodePointUnits
    ? WideCodePointUnitsSpec
    : !_textHelpers.Contains(name)
    ? narrow
    : new(_wideForms.Aggregate(narrow.Code, (code, form) => code.Replace(form.Bytes, form.Units, StringComparison.Ordinal)), name == RegexTest ? ["<algorithm>", .. narrow.Headers] : narrow.Headers);

}
