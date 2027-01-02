namespace Polypiler.Core.Backends.Cpp;

internal static partial class CppHelpers {

  /// <summary>The code point at an index: two halves of a surrogate pair are one (The Unicode Standard, table 3-5), any other unit is itself.</summary>
  public const string CodePointAt = "ply_code_point_at";

  /// <summary>The number of units of the code point at an index.</summary>
  public const string CodePointUnits = "ply_code_point_units";

  private static HelperSpec CodePointAtSpec => new("""
    std::int32_t ply_code_point_at(const std::u16string& s, std::int32_t index) {
      if (index < 0 || static_cast<std::size_t>(index) >= s.size())
        throw std::out_of_range("index out of range");
      const auto at = static_cast<std::size_t>(index);
      const std::int32_t unit = s[at];
      if ((unit & 0xFC00) != 0xD800 || at + 1 == s.size() || (s[at + 1] & 0xFC00) != 0xDC00)
        return unit;
      return 0x10000 + ((unit & 0x3FF) << 10) + (s[at + 1] & 0x3FF);
    }
    """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]);

  /// <remarks>A <c>std::string</c> holds no half of a pair, so there every unit is a code point.</remarks>
  private static HelperSpec CodePointUnitsSpec => new("""
    std::int32_t ply_code_point_units(const std::string& s, std::int32_t index) {
      if (index < 0 || static_cast<std::size_t>(index) >= s.size())
        throw std::out_of_range("index out of range");
      return 1;
    }
    """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]);

  private static HelperSpec WideCodePointUnitsSpec => new("""
    std::int32_t ply_code_point_units(const std::u16string& s, std::int32_t index) {
      return ply_code_point_at(s, index) > 0xFFFF ? 2 : 1;
    }
    """, ["<cstdint>", "<string>"]);

}
