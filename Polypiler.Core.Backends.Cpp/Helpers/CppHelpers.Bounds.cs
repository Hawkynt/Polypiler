namespace Polypiler.Core.Backends.Cpp;

/// <summary>Floating-point numbers within bounds that are not known, and rounded to decimal digits (#3871).</summary>
internal static partial class CppHelpers {

  public const string Clamp = "ply_clamp";
  public const string RoundDigits = "ply_round_digits";

  // std::clamp is undefined for a low bound above the high one and for a NaN bound, which no comparison finds.
  private static HelperSpec ClampSpec => new("""
    template <typename T>
    T ply_clamp(T value, T low, T high) {
      if (low > high)
        throw std::invalid_argument("low bound above the high one");
      return value < low ? low : (value > high ? high : value);
    }
    """, ["<stdexcept>"]);

  // The modes of .NET's MidpointRounding: to even, away from zero, to zero, down, up. Every power is exact.
  private static HelperSpec RoundDigitsSpec => new("""
    template <int Mode, typename T>
    T ply_round_digits(T value, std::int32_t digits) {
      constexpr bool is_single = sizeof(T) == 4;
      if (digits < 0 || digits > (is_single ? 6 : 15))
        throw std::out_of_range("number of digits out of range");
      if (!(std::fabs(value) < (is_single ? static_cast<T>(1e8) : static_cast<T>(1e16))))
        return value;
      T power = 1;
      for (std::int32_t i = 0; i < digits; ++i)
        power *= 10;
      const T scaled = value * power;
      if constexpr (Mode == 0)
        return std::nearbyint(scaled) / power;
      else if constexpr (Mode == 1)
        return std::round(scaled) / power;
      else if constexpr (Mode == 2)
        return std::trunc(scaled) / power;
      else if constexpr (Mode == 3)
        return std::floor(scaled) / power;
      else
        return std::ceil(scaled) / power;
    }
    """, ["<cmath>", "<cstdint>", "<stdexcept>"]);

}
