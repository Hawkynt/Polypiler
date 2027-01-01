namespace Polypiler.Core.Backends.Cpp;

/// <summary>ECMA-262's <c>parseInt</c> of a text that is read into an integer at once (#4744).</summary>
internal static partial class CppHelpers {

  /// <summary>The value of a text that is one to eight digits and nothing else, or -1.</summary>
  public const string ShortDigits = "ply_short_digits";

  /// <summary><c>parseInt</c> as an integer of a type.</summary>
  public const string ParseInt = "ply_parse_int";

  /// <summary>ToInt32 of <c>parseInt</c>.</summary>
  public const string ParseInt32 = "ply_parse_int32";

  // Eight digits of the radix 36 are below 2^42, which a double holds exactly: the integer is what it gives.
  private static HelperSpec ShortDigitsSpec => new("""
    // The value of a text of one to eight digits and nothing else, or -1.
    std::int64_t ply_short_digits(std::string_view text, std::int32_t radix) {
      if (text.empty() || text.size() > 8 || radix < 2 || radix > 36)
        return -1;
      std::int64_t value = 0;
      for (const char unit : text) {
        const int lower = static_cast<unsigned char>(unit) | 0x20;
        const int digit = unit >= '0' && unit <= '9' ? unit - '0' : lower >= 'a' && lower <= 'z' ? lower - 'a' + 10 : 36;
        if (digit >= radix)
          return -1;
        value = value * radix + digit;
      }
      return value;
    }
    """, ["<cstdint>", "<string_view>"]);

  private static HelperSpec ParseIntSpec => new("""
    template <typename T, bool Trap>
    T ply_parse_int(std::string_view text, std::int32_t radix) {
      const std::int64_t value = ply_short_digits(text, radix);
      if (value >= 0 && static_cast<std::uint64_t>(value) <= static_cast<std::uint64_t>(std::numeric_limits<T>::max()))
        return static_cast<T>(value);
      return ply_float_to_int<T, Trap>(ply_parse_int_ecma(text, radix));
    }
    """, ["<cstdint>", "<limits>", "<string_view>"]);

  private static HelperSpec ParseInt32Spec => new("""
    std::int32_t ply_parse_int32(std::string_view text, std::int32_t radix) {
      const std::int64_t value = ply_short_digits(text, radix);
      return value >= 0 ? static_cast<std::int32_t>(static_cast<std::uint32_t>(value)) : ply_to_int32(ply_parse_int_ecma(text, radix));
    }
    """, ["<cstdint>", "<string_view>"]);

}
