using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Minimal, warning-free, UB-free static C++ helper definitions emitted into the anonymous namespace
/// of generated <c>.cpp</c> files only when referenced.
/// </summary>
internal static partial class CppHelpers {

  public const string CheckedAdd = "ply_checked_add";
  public const string CheckedSub = "ply_checked_sub";
  public const string CheckedMul = "ply_checked_mul";
  public const string CheckedNeg = "ply_checked_neg";
  public const string IntDiv = "ply_div";
  public const string IntRem = "ply_rem";
  public const string ArithShiftRight = "ply_ashr";
  public const string ShiftedWord = "ply_shifted_word";
  public const string CheckedConv = "ply_checked_conv";
  public const string FloatToInt = "ply_float_to_int";
  public const string ToInt32 = "ply_to_int32";
  public const string RoundHalfUp = "ply_round_half_up";
  public const string ParseIntEcma = "ply_parse_int_ecma";
  public const string DecimalEnd = "ply_decimal_end";
  public const string DecimalValue = "ply_decimal_value";
  public const string ParseRealEcma = "ply_parse_real_ecma";
  public const string ParseNumberEcma = "ply_parse_number_ecma";
  public const string ParseFloatEcma = "ply_parse_float_ecma";
  public const string NetNumber = "ply_net_number";
  public const string ParseNet = "ply_parse_net";
  public const string ParseRealNet = "ply_parse_real_net";
  public const string FloatMin = "ply_fmin";
  public const string FloatMax = "ply_fmax";
  public const string IntAbs = "ply_abs";
  public const string FloatSign = "ply_fsign";
  public const string IntSign = "ply_isign";
  public const string BitCast17 = "ply_bit_cast";
  public const string Rotl17 = "ply_rotl";
  public const string Rotr17 = "ply_rotr";
  public const string Clz17 = "ply_clz";
  public const string Ctz17 = "ply_ctz";
  public const string PopCount17 = "ply_popcount";
  public const string ByteSwap = "ply_byteswap";
  public const string LoadEndian = "ply_load_endian";
  public const string StoreEndian = "ply_store_endian";
  public const string LoadView = "ply_load_view";
  public const string StoreView = "ply_store_view";
  public const string NewArray = "ply_new_array";

  /// <summary>Makes an array of a length and a value for its elements.</summary>
  public const string FilledArray = "ply_filled_array";

  /// <summary>Makes a <c>std::array</c> of one value.</summary>
  public const string FilledFrame = "ply_filled_frame";
  public const string ArrayAt = "ply_at";
  public const string ArrayCopy = "ply_array_copy";
  public const string TableCopy = "ply_table_copy";
  public const string Unwrap = "ply_unwrap";
  public const string NonNull = "ply_nonnull";
  public const string Deref = "ply_deref";
  public const string Cast = "ply_cast";
  public const string ScopeGuard = "ply_finally";
  public const string ThrowingGuard = "ply_finally_throwing";
  public const string StrCodeUnitAt = "ply_str_at";
  public const string StrFromCodeUnits = "ply_str_from_units";
  public const string StrOfCodeUnits = "ply_str_of_units";
  public const string StrToCodeUnits = "ply_str_to_units";
  public const string StrRepeat = "ply_str_repeat";
  public const string StrSubstring = "ply_str_sub";
  public const string StrView = "ply_str_view";
  public const string StrCompare = "ply_str_cmp";
  public const string StrIndexOf = "ply_str_index_of";
  public const string StrLastIndexOf = "ply_str_last_index_of";
  public const string UnitIndexOf = "ply_unit_index_of";
  public const string UnitLastIndexOf = "ply_unit_last_index_of";
  public const string StrStartsWith = "ply_str_starts_with";
  public const string StrEndsWith = "ply_str_ends_with";
  public const string StrReplaceAll = "ply_str_replace_all";
  public const string StrReplaceFirst = "ply_str_replace_first";
  public const string StrSplit = "ply_str_split";
  public const string StrJoin = "ply_str_join";
  public const string StrTrim = "ply_str_trim";
  public const string StrPad = "ply_str_pad";
  public const string AllUnits = "ply_all_units";
  public const string AnyUnit = "ply_any_unit";
  public const string RegexTest = "ply_regex_test";
  public const string ListRemoveLast = "ply_list_pop";
  public const string ListInsert = "ply_list_insert";
  public const string ListRemoveAt = "ply_list_remove_at";
  public const string ValueEquals = "ply_equals";
  public const string ListIndexOf = "ply_list_index_of";
  public const string ListIndexOfEquals = "ply_list_index_of_equals";
  public const string GenericCompare = "ply_compare";
  public const string FormatFloat = "ply_format_float";
  public const string ToFixed = "ply_to_fixed";
  public const string FixedNet = "ply_fixed_net";
  public const string ToRadix = "ply_to_radix";
  public const string ToUtf16 = "ply_to_u16";
  public const string ToUtf8 = "ply_to_utf8";
  public const string ToBytes = "ply_to_bytes";
  public const string Widen = "ply_widen";
  public const string NumberText = "ply_number_text";
  public const string PlyTask = "PlyTask";
  public const string PlySpan = "PlySpan";
  public const string PlyMemory = "PlyMemory";
  public const string PlyMap = "PlyMap";
  public const string PlySet = "PlySet";
  public const string WhenAll = "ply_when_all_list";
  public const string NonNullFn = "ply_nonnull_fn";
  public const string ViewOf = "ply_view_of";
  public const string ViewSlice = "ply_view_slice";
  public const string ViewCopy = "ply_view_copy";
  public const string ViewTryCopy = "ply_view_try_copy";
  public const string ViewEqual = "ply_view_equal";
  public const string ViewReinterpret = "ply_view_reinterpret";
  public const string ToVector = "ply_to_vector";
  public const string Fill = "ply_fill";
  public const string Pin = "ply_pin";
  public const string PtrLoad = "ply_ptr_load";
  public const string PtrStore = "ply_ptr_store";
  public const string PtrAdd = "ply_ptr_add";
  public const string Pext = "ply_pext";
  public const string Pdep = "ply_pdep";
  public const string ListRemoveLastRef = "ply_list_pop_ref";
  public const string UnionAs = "ply_union_as";
  public const string PlyVariant = "PlyVariant";
  public const string AnyObject = "ply_any_object";
  public const string HostRandom = "ply_random";
  public const string HostSecureBytes = "ply_secure_bytes";
  public const string HostWallClock = "ply_wall_clock";
  public const string HostMonotonicClock = "ply_monotonic_clock";

  public sealed record HelperSpec(string Code, string[] Headers);

  public static IReadOnlyList<string> Order { get; } = [
    PlyBigInt, PlyTask, PlySpan, PlyMemory, PlyMap, PlySet, PlyVariant,
    CheckedAdd, CheckedSub, CheckedMul, CheckedNeg, IntDiv, IntRem, ArithShiftRight, ShiftedWord,
    PostIncrement, PostDecrement, PreIncrement, PreDecrement,
    CheckedConv, FloatToInt, ToInt32, RoundHalfUp, NumberText, ParseIntEcma, ShortDigits, ParseInt, ParseInt32, DecimalEnd, DecimalValue, ParseRealEcma, ParseNumberEcma, ParseFloatEcma, NetNumber, ParseNet, ParseRealNet, FloatMin, FloatMax, Clamp, RoundDigits, IntAbs, FloatSign, IntSign,
    BitCast17, Rotl17, Rotr17, Clz17, Ctz17, PopCount17, ByteSwap, Pext, Pdep,
    LoadEndian, StoreEndian, LoadView, StoreView, NewArray, FilledArray, FilledFrame, ArrayAt, Put, ListItem, ArrayCopy, TableCopy, Append, AppendItems, AppendAll, Join,
    Unwrap, NonNull, Deref, NonNullFn, Cast, UnionAs, AnyObject, ScopeGuard, ThrowingGuard, WhenAll,
    ViewOf, ViewSlice, ViewCopy, ViewTryCopy, ViewEqual, ViewReinterpret, ToVector, Fill,
    Pin, PtrLoad, PtrStore, PtrAdd,
    StrCodeUnitAt, CodePointAt, CodePointUnits, StrFromCodeUnits, StrOfCodeUnits, StrToCodeUnits, StrRepeat, StrSubstring, StrView,
    StrCompare, StrIndexOf, StrLastIndexOf, UnitIndexOf, UnitLastIndexOf, StrStartsWith, StrEndsWith,
    StrReplaceAll, StrReplaceFirst, StrSplit, StrJoin, StrTrim, StrPad,
    AllUnits, AnyUnit, RegexTest,
    ListRemoveLast, ListRemoveLastRef, ListInsert, ListRemoveAt, ListTake, ListFront, Kept, ValueEquals, ListIndexOf, ListIndexOfEquals,
    GenericCompare, FormatFloat, ToFixed, FixedNet, ToRadix, Widen, ToUtf16, ToUtf8, ToBytes,
    HostRandom, HostSecureBytes, HostWallClock, HostMonotonicClock
  ];

  private static readonly Dictionary<string, HelperSpec> _specs = new(StringComparer.Ordinal) {
    [PlyBigInt] = new(BigIntSource, ["<algorithm>", "<cmath>", "<cstddef>", "<cstdint>", "<initializer_list>", "<stdexcept>", "<type_traits>", "<utility>", "<vector>"]),

    [PostIncrement] = StepOf(PostIncrement, '+', isPostfix: true),
    [PostDecrement] = StepOf(PostDecrement, '-', isPostfix: true),
    [PreIncrement] = StepOf(PreIncrement, '+', isPostfix: false),
    [PreDecrement] = StepOf(PreDecrement, '-', isPostfix: false),
    [Append] = AppendSpec,
    [Put] = PutSpec,
    [AppendItems] = AppendItemsSpec,
    [AppendAll] = AppendAllSpec,
    [Join] = JoinSpec,
    [ListTake] = ListTakeSpec,
    [ListFront] = ListFrontSpec,
    [Kept] = KeptSpec,
    [ShortDigits] = ShortDigitsSpec,
    [ParseInt] = ParseIntSpec,
    [ParseInt32] = ParseInt32Spec,
    [Clamp] = ClampSpec,
    [RoundDigits] = RoundDigitsSpec,

    [CheckedAdd] = new("""
      template <typename T>
      T ply_checked_add(T a, T b) {
        if constexpr (std::is_signed_v<T>) {
          if ((b > 0 && a > std::numeric_limits<T>::max() - b) ||
              (b < 0 && a < std::numeric_limits<T>::min() - b))
            throw std::overflow_error("integer overflow");
          using U = std::make_unsigned_t<T>;
          return static_cast<T>(static_cast<U>(a) + static_cast<U>(b));
        } else {
          if (a > std::numeric_limits<T>::max() - b)
            throw std::overflow_error("integer overflow");
          return static_cast<T>(a + b);
        }
      }
      """, ["<limits>", "<stdexcept>", "<type_traits>"]),

    [CheckedSub] = new("""
      template <typename T>
      T ply_checked_sub(T a, T b) {
        if constexpr (std::is_signed_v<T>) {
          if ((b < 0 && a > std::numeric_limits<T>::max() + b) ||
              (b > 0 && a < std::numeric_limits<T>::min() + b))
            throw std::overflow_error("integer overflow");
          using U = std::make_unsigned_t<T>;
          return static_cast<T>(static_cast<U>(a) - static_cast<U>(b));
        } else {
          if (a < b)
            throw std::overflow_error("integer overflow");
          return static_cast<T>(a - b);
        }
      }
      """, ["<limits>", "<stdexcept>", "<type_traits>"]),

    [CheckedMul] = new("""
      template <typename T>
      T ply_checked_mul(T a, T b) {
        if constexpr (std::is_signed_v<T>) {
          constexpr T hi = std::numeric_limits<T>::max();
          constexpr T lo = std::numeric_limits<T>::min();
          if (a > 0) {
            if (b > 0 ? (a > hi / b) : (b < lo / a))
              throw std::overflow_error("integer overflow");
          } else if (a < 0) {
            if (b > 0 ? (a < lo / b) : (b < 0 && a < hi / b))
              throw std::overflow_error("integer overflow");
          }
          using U = std::make_unsigned_t<T>;
          return static_cast<T>(static_cast<U>(a) * static_cast<U>(b));
        } else {
          if (b != 0 && a > std::numeric_limits<T>::max() / b)
            throw std::overflow_error("integer overflow");
          return static_cast<T>(a * b);
        }
      }
      """, ["<limits>", "<stdexcept>", "<type_traits>"]),

    [CheckedNeg] = new("""
      template <typename T>
      T ply_checked_neg(T a) {
        if (a == std::numeric_limits<T>::min())
          throw std::overflow_error("integer overflow");
        return static_cast<T>(-a);
      }
      """, ["<limits>", "<stdexcept>"]),

    [IntDiv] = new("""
      template <typename T>
      T ply_div(T a, T b) {
        if (b == 0)
          throw std::domain_error("divide by zero");
        if constexpr (std::is_signed_v<T>) {
          if (a == std::numeric_limits<T>::min() && b == static_cast<T>(-1))
            throw std::overflow_error("integer overflow");
        }
        return static_cast<T>(a / b);
      }
      """, ["<limits>", "<stdexcept>", "<type_traits>"]),

    [IntRem] = new("""
      template <typename T>
      T ply_rem(T a, T b) {
        if (b == 0)
          throw std::domain_error("divide by zero");
        if constexpr (std::is_signed_v<T>) {
          if (a == std::numeric_limits<T>::min() && b == static_cast<T>(-1))
            throw std::overflow_error("integer overflow");
        }
        return static_cast<T>(a % b);
      }
      """, ["<limits>", "<stdexcept>", "<type_traits>"]),

    [ArithShiftRight] = new("""
      template <typename T>
      T ply_ashr(T a, std::int32_t b) {
        using U = std::make_unsigned_t<T>;
        constexpr unsigned bits = static_cast<unsigned>(sizeof(T) * 8);
        const unsigned s = static_cast<unsigned>(b) & (bits - 1u);
        if (s == 0u)
          return a;
        const U u = static_cast<U>(a);
        return a < 0
          ? static_cast<T>((u >> s) | (static_cast<U>(~U{0}) << (bits - s)))
          : static_cast<T>(u >> s);
      }
      """, ["<cstdint>", "<type_traits>"]),

    // The low 64 bits of a number of any size: beyond the word stands its sign, and a negative count goes the other way.
    [ShiftedWord] = new("""
      template <typename T>
      std::uint64_t ply_shifted_word(T value, std::int32_t count) {
        const std::uint64_t word = static_cast<std::uint64_t>(value);
        if (count < 0)
          return count > -64 ? word << -count : 0u;
        if constexpr (std::is_signed_v<T>) {
          if (value < 0)
            return count < 64 ? ~(~word >> count) : ~std::uint64_t{0};
        }
        return count < 64 ? word >> count : 0u;
      }
      """, ["<cstdint>", "<type_traits>"]),

    [CheckedConv] = new("""
      template <typename Dst, typename Src>
      Dst ply_checked_conv(Src value) {
        if constexpr (std::is_signed_v<Src> == std::is_signed_v<Dst>) {
          if (value < std::numeric_limits<Dst>::min() || value > std::numeric_limits<Dst>::max())
            throw std::overflow_error("integer overflow");
        } else if constexpr (std::is_signed_v<Src>) {
          if (value < 0)
            throw std::overflow_error("integer overflow");
          using USrc = std::make_unsigned_t<Src>;
          if (static_cast<USrc>(value) > std::numeric_limits<Dst>::max())
            throw std::overflow_error("integer overflow");
        } else {
          using UDst = std::make_unsigned_t<Dst>;
          if (value > static_cast<UDst>(std::numeric_limits<Dst>::max()))
            throw std::overflow_error("integer overflow");
        }
        return static_cast<Dst>(value);
      }
      """, ["<limits>", "<stdexcept>", "<type_traits>"]),

    // Between the limits the cast of C++ cuts the fraction off itself; outside of them it is undefined.
    [FloatToInt] = new("""
      template <typename Dst, bool Trap, typename Src>
      Dst ply_float_to_int(Src value) {
        constexpr int bits = static_cast<int>(sizeof(Dst) * 8);
        constexpr double lo = std::is_signed_v<Dst> ? -static_cast<double>(1ULL << (bits - 1)) : 0.0;
        constexpr double hi_excl = std::is_signed_v<Dst>
          ? static_cast<double>(1ULL << (bits - 1))
          : (bits == 64 ? 18446744073709551616.0 : static_cast<double>(1ULL << bits));
        const double number = static_cast<double>(value);
        if (number >= lo && number < hi_excl)
          return static_cast<Dst>(number);
        if constexpr (Trap) {
          // Only the fraction is below the least value: -0.5 is 0.
          if (number < lo && number > lo - 1.0)
            return std::numeric_limits<Dst>::min();
          throw std::overflow_error("integer overflow");
        } else {
          if (std::isnan(number))
            return Dst{0};
          return number < lo ? std::numeric_limits<Dst>::min() : std::numeric_limits<Dst>::max();
        }
      }
      """, ["<cmath>", "<limits>", "<stdexcept>", "<type_traits>"]),

    // ECMA-262's ToInt32: the conversion through std::int64_t where C++ defines it, the exact remainder of 2^32 elsewhere, NaN for the infinities.
    [ToInt32] = new("""
      std::int32_t ply_to_int32(double value) {
        if (!(value > -9223372036854775808.0 && value < 9223372036854775808.0)) {
          value = std::fmod(value, 4294967296.0);
          if (std::isnan(value))
            return 0;
        }
        return static_cast<std::int32_t>(static_cast<std::uint32_t>(static_cast<std::int64_t>(value)));
      }
      """, ["<cmath>", "<cstdint>"]),

    // ECMA-262's Math.round: a tie goes towards positive infinity, and a zero keeps the sign of the operand.
    [RoundHalfUp] = new("""
      template <typename T>
      T ply_round_half_up(T value) {
        const T floor = std::floor(value);
        const T rounded = value - floor >= T{0.5} ? floor + T{1} : floor;
        return rounded == T{0} ? std::copysign(T{0}, value) : rounded;
      }
      """, ["<cmath>"]),

    // ECMA-262's parseInt; the radix 0 is none. Ten digits of any radix are below 2^53 and exact. A radix that is a
    // power of two keeps at least 59 bits of the digits, the lowest of them set where one behind was, so that the
    // conversion rounds as the whole number would. For the radices ECMA-262 leaves open the runs of 32-bit products
    // are V8's (NumberTextOperations.Approximated). A decimal text is digits alone, which no locale changes.
    [ParseIntEcma] = new("""
      double ply_parse_int_ecma(std::string_view text, std::int32_t radix) {
        const auto digit = [text](std::size_t i) -> std::int32_t {
          const auto c = static_cast<unsigned char>(text[i]);
          if (c >= '0' && c <= '9')
            return c - '0';
          const int lower = c | 0x20;
          return lower >= 'a' && lower <= 'z' ? lower - 'a' + 10 : 36;
        };
        const auto space = [](unsigned char c) { return (c >= '\t' && c <= '\r') || c == ' ' || c == 0xA0; };
        std::size_t at = 0;
        while (at < text.size() && space(static_cast<unsigned char>(text[at])))
          ++at;
        const bool negative = at < text.size() && text[at] == '-';
        if (negative || (at < text.size() && text[at] == '+'))
          ++at;
        if ((radix == 0 || radix == 16) && at + 1 < text.size() && text[at] == '0' && (text[at + 1] == 'x' || text[at + 1] == 'X')) {
          at += 2;
          radix = 16;
        }
        if (radix == 0)
          radix = 10;
        std::size_t end = at;
        if (radix >= 2 && radix <= 36)
          while (end < text.size() && digit(end) < radix)
            ++end;
        if (end == at)
          return std::numeric_limits<double>::quiet_NaN();

        const auto base = static_cast<std::uint32_t>(radix);
        double value = 0.0;
        if (end - at <= 10 || (base & (base - 1)) == 0) {
          std::uint64_t kept = 0;
          int dropped = 0;
          int bits = 0;
          while ((base >> bits) > 1)
            ++bits;
          for (; at < end; ++at) {
            const auto next = static_cast<std::uint64_t>(digit(at));
            if (kept < (std::uint64_t{1} << 58)) {
              kept = kept * base + next;
            } else {
              ++dropped;
              kept |= next != 0 ? 1U : 0U;
            }
          }
          value = static_cast<double>(kept);
          if (dropped > 0)
            value = std::ldexp(value, dropped * bits);
        } else if (base == 10) {
          value = std::strtod(std::string(text.substr(at, end - at)).c_str(), nullptr);
        } else {
          while (at < end && text[at] == '0')
            ++at;
          while (at < end) {
            std::uint32_t part = 0;
            std::uint32_t scale = 1;
            for (; at < end && scale * base <= 119304647U; ++at) {
              part = part * base + static_cast<std::uint32_t>(digit(at));
              scale *= base;
            }
            value *= static_cast<double>(scale);
            value += static_cast<double>(part);
          }
        }
        return negative ? -value : value;
      }
      """, ["<cmath>", "<cstddef>", "<cstdint>", "<cstdlib>", "<limits>", "<string>", "<string_view>"]),

    // Behind the longest decimal literal without a sign from a position on, or the position itself without one: ECMA-262's
    // StrUnsignedDecimalLiteral without Infinity, and with Groups the one of .NET, whose digits in front of the point take commas.
    [DecimalEnd] = new("""
      template <bool Groups>
      std::size_t ply_decimal_end(std::string_view text, std::size_t at) {
        const auto digits = [text](std::size_t from) {
          while (from < text.size() && text[from] >= '0' && text[from] <= '9')
            ++from;
          return from;
        };
        const std::size_t whole = digits(at);
        std::size_t end = whole;
        if constexpr (Groups)
          while (end > at && end < text.size() && text[end] == ',')
            end = digits(end + 1);
        if (end < text.size() && text[end] == '.') {
          const std::size_t fraction = digits(end + 1);
          if (whole == at && fraction == end + 1)
            return at;
          end = fraction;
        }
        if (end > at && end < text.size() && (text[end] == 'e' || text[end] == 'E')) {
          std::size_t mark = end + 1;
          if (mark < text.size() && (text[mark] == '+' || text[mark] == '-'))
            ++mark;
          const std::size_t exponent = digits(mark);
          if (exponent > mark)
            end = exponent;
        }
        return end;
      }
      """, ["<cstddef>", "<string_view>"]),

    // The number nearest to a decimal literal with an optional sign. Without its point it reads the same in every locale;
    // std::from_chars would need none of this, but libc++ has it for floating-point types from LLVM 20 on.
    [DecimalValue] = new("""
      template <typename T>
      T ply_decimal_value(std::string_view literal) {
        std::string digits;
        std::int64_t exponent = 0;
        bool fraction = false;
        std::size_t at = 0;
        for (; at < literal.size() && literal[at] != 'e' && literal[at] != 'E'; ++at) {
          if (literal[at] == '.') {
            fraction = true;
          } else if (literal[at] != ',') {
            digits += literal[at];
            if (fraction)
              --exponent;
          }
        }
        if (at < literal.size()) {
          ++at;
          const bool negative = literal[at] == '-';
          if (negative || literal[at] == '+')
            ++at;
          std::int64_t written = 0;
          for (; at < literal.size(); ++at)
            if (written < 1000000000000)
              written = written * 10 + (literal[at] - '0');
          exponent += negative ? -written : written;
        }
        digits.append(1, 'e').append(std::to_string(exponent));
        if constexpr (std::is_same_v<T, float>)
          return std::strtof(digits.c_str(), nullptr);
        else
          return std::strtod(digits.c_str(), nullptr);
      }
      """, ["<cstddef>", "<cstdint>", "<cstdlib>", "<string>", "<string_view>", "<type_traits>"]),

    // The longest prefix that is a number of ECMA-262 without a radix, and its length; a NaN and 0 without one.
    [ParseRealEcma] = new("""
      std::pair<double, std::size_t> ply_parse_real_ecma(std::string_view text) {
        const std::size_t start = !text.empty() && (text[0] == '+' || text[0] == '-') ? 1 : 0;
        if (text.substr(start, 8) == "Infinity")
          return {text[0] == '-' ? -std::numeric_limits<double>::infinity() : std::numeric_limits<double>::infinity(), start + 8};
        const std::size_t end = ply_decimal_end<false>(text, start);
        if (end == start)
          return {std::numeric_limits<double>::quiet_NaN(), 0};
        return {ply_decimal_value<double>(text.substr(0, end)), end};
      }
      """, ["<cstddef>", "<limits>", "<string_view>", "<utility>"]),

    // ECMA-262's StringToNumber: Number(s) and +s.
    [ParseNumberEcma] = new("""
      double ply_parse_number_ecma(std::string_view text) {
        constexpr std::string_view space = "\t\n\v\f\r \xA0";
        const std::size_t first = text.find_first_not_of(space);
        if (first == std::string_view::npos)
          return 0.0;
        text = text.substr(first, text.find_last_not_of(space) + 1 - first);
        if (text.size() > 2 && text[0] == '0') {
          const char mark = static_cast<char>(text[1] | 0x20);
          const std::int32_t radix = mark == 'x' ? 16 : mark == 'o' ? 8 : mark == 'b' ? 2 : 0;
          if (radix != 0) {
            constexpr std::string_view digits = "0123456789abcdefABCDEF";
            text.remove_prefix(2);
            if (text.find_first_not_of(radix == 16 ? digits : digits.substr(0, static_cast<std::size_t>(radix))) != std::string_view::npos)
              return std::numeric_limits<double>::quiet_NaN();
            return ply_parse_int_ecma(text, radix);
          }
        }
        const auto [value, length] = ply_parse_real_ecma(text);
        return length == text.size() ? value : std::numeric_limits<double>::quiet_NaN();
      }
      """, ["<cstddef>", "<cstdint>", "<limits>", "<string_view>"]),

    // ECMA-262's parseFloat.
    [ParseFloatEcma] = new("""
      double ply_parse_float_ecma(std::string_view text) {
        text.remove_prefix(std::min(text.size(), text.find_first_not_of("\t\n\v\f\r \xA0")));
        return ply_parse_real_ecma(text).first;
      }
      """, ["<algorithm>", "<string_view>"]),

    // The sign and the digits of a text .NET parses with the invariant culture, by NumberStyles.Integer or by Float and
    // AllowThousands, whose end digits_end finds: without the white space around them and the NUL units at the end; empty for a text of another form.
    [NetNumber] = new("""
      template <typename End>
      std::string_view ply_net_number(std::string_view text, End digits_end) {
        const auto space = [](char c) { return c == ' ' || (c >= '\t' && c <= '\r'); };
        std::size_t first = 0;
        while (first < text.size() && space(text[first]))
          ++first;
        const std::size_t digits = first < text.size() && (text[first] == '-' || text[first] == '+') ? first + 1 : first;
        const std::size_t last = digits_end(text, digits);
        std::size_t end = last;
        while (end < text.size() && space(text[end]))
          ++end;
        while (end < text.size() && text[end] == '\0')
          ++end;
        return last > digits && end == text.size() ? text.substr(first, last - first) : std::string_view{};
      }
      """, ["<cstddef>", "<string_view>"]),

    // .NET's Parse of an integer: the form of the text is checked before the range of the type.
    [ParseNet] = new("""
      template <typename T>
      T ply_parse_net(std::string_view text) {
        std::string_view number = ply_net_number(text, [](std::string_view all, std::size_t at) {
          while (at < all.size() && all[at] >= '0' && all[at] <= '9')
            ++at;
          return at;
        });
        if (number.empty())
          throw std::invalid_argument("invalid format");
        const bool negative = number[0] == '-';
        if (number[0] == '+' || (std::is_unsigned_v<T> && negative))
          number.remove_prefix(1);
        T value{};
        const bool inside = std::from_chars(number.data(), number.data() + number.size(), value).ec == std::errc{};
        if (!inside || (std::is_unsigned_v<T> && negative && value != 0))
          throw std::overflow_error("integer overflow");
        return value;
      }
      """, ["<charconv>", "<cstddef>", "<stdexcept>", "<string_view>", "<system_error>", "<type_traits>"]),

    // .NET's Parse of a floating-point number: digits, or a name in any case between the white space of Unicode.
    [ParseRealNet] = new("""
      template <typename T>
      T ply_parse_real_net(std::string_view text) {
        const std::string_view number = ply_net_number(text, ply_decimal_end<true>);
        if (!number.empty())
          return ply_decimal_value<T>(number);
        constexpr std::string_view space = "\t\n\v\f\r \x85\xA0";
        text.remove_prefix(std::min(text.size(), text.find_first_not_of(space)));
        text = text.substr(0, text.find_last_not_of(space) + 1);
        const bool negative = !text.empty() && text[0] == '-';
        if (negative || (!text.empty() && text[0] == '+'))
          text.remove_prefix(1);
        const auto is = [text](std::string_view name) {
          return std::equal(text.begin(), text.end(), name.begin(), name.end(), [](char unit, char letter) { return (unit | 0x20) == letter; });
        };
        if (is("infinity"))
          return negative ? -std::numeric_limits<T>::infinity() : std::numeric_limits<T>::infinity();
        if (is("nan"))
          return std::numeric_limits<T>::quiet_NaN();
        throw std::invalid_argument("invalid format");
      }
      """, ["<algorithm>", "<limits>", "<stdexcept>", "<string_view>"]),

    [FloatMin] = new("""
      template <typename T>
      T ply_fmin(T a, T b) {
        if (std::isnan(a)) return a;
        if (std::isnan(b)) return b;
        if (a < b) return a;
        if (b < a) return b;
        return std::signbit(a) ? a : b;
      }
      """, ["<cmath>"]),

    [FloatMax] = new("""
      template <typename T>
      T ply_fmax(T a, T b) {
        if (std::isnan(a)) return a;
        if (std::isnan(b)) return b;
        if (a > b) return a;
        if (b > a) return b;
        return std::signbit(b) ? a : b;
      }
      """, ["<cmath>"]),

    [IntAbs] = new("""
      template <typename T>
      T ply_abs(T a) {
        if (a == std::numeric_limits<T>::min())
          throw std::overflow_error("integer overflow");
        return a < 0 ? static_cast<T>(-a) : a;
      }
      """, ["<limits>", "<stdexcept>"]),

    [FloatSign] = new("""
      template <typename T>
      std::int32_t ply_fsign(T a) {
        if (std::isnan(a))
          throw std::runtime_error("NaN has no sign");
        return a < T{0} ? -1 : (a > T{0} ? 1 : 0);
      }
      """, ["<cmath>", "<cstdint>", "<stdexcept>"]),

    [IntSign] = new("""
      template <typename T>
      std::int32_t ply_isign(T a) {
        if constexpr (std::is_signed_v<T>)
          return a < 0 ? -1 : (a > 0 ? 1 : 0);
        else
          return a > 0 ? 1 : 0;
      }
      """, ["<cstdint>", "<type_traits>"]),

    [BitCast17] = new("""
      template <typename Dst, typename Src>
      Dst ply_bit_cast(Src value) {
        static_assert(sizeof(Dst) == sizeof(Src));
        Dst result{};
        std::memcpy(&result, &value, sizeof(Dst));
        return result;
      }
      """, ["<cstring>"]),

    [Rotl17] = new("""
      template <typename T>
      T ply_rotl(T value, std::int32_t count) {
        using U = std::make_unsigned_t<T>;
        constexpr unsigned bits = static_cast<unsigned>(sizeof(T) * 8);
        const unsigned s = static_cast<unsigned>(count) & (bits - 1u);
        const U u = static_cast<U>(value);
        return s == 0u ? value : static_cast<T>((u << s) | (u >> (bits - s)));
      }
      """, ["<cstdint>", "<type_traits>"]),

    [Rotr17] = new("""
      template <typename T>
      T ply_rotr(T value, std::int32_t count) {
        using U = std::make_unsigned_t<T>;
        constexpr unsigned bits = static_cast<unsigned>(sizeof(T) * 8);
        const unsigned s = static_cast<unsigned>(count) & (bits - 1u);
        const U u = static_cast<U>(value);
        return s == 0u ? value : static_cast<T>((u >> s) | (u << (bits - s)));
      }
      """, ["<cstdint>", "<type_traits>"]),

    [Clz17] = new("""
      template <typename T>
      std::int32_t ply_clz(T value) {
        using U = std::make_unsigned_t<T>;
        constexpr int bits = static_cast<int>(sizeof(T) * 8);
        U u = static_cast<U>(value);
        if (u == 0)
          return bits;
        int count = 0;
        const U msb = U{1} << (bits - 1);
        while ((u & msb) == 0) {
          u <<= 1;
          ++count;
        }
        return count;
      }
      """, ["<cstdint>", "<type_traits>"]),

    [Ctz17] = new("""
      template <typename T>
      std::int32_t ply_ctz(T value) {
        using U = std::make_unsigned_t<T>;
        constexpr int bits = static_cast<int>(sizeof(T) * 8);
        U u = static_cast<U>(value);
        if (u == 0)
          return bits;
        int count = 0;
        while ((u & U{1}) == 0) {
          u >>= 1;
          ++count;
        }
        return count;
      }
      """, ["<cstdint>", "<type_traits>"]),

    [PopCount17] = new("""
      template <typename T>
      std::int32_t ply_popcount(T value) {
        using U = std::make_unsigned_t<T>;
        U u = static_cast<U>(value);
        int count = 0;
        while (u != 0) {
          u &= static_cast<U>(u - 1);
          ++count;
        }
        return count;
      }
      """, ["<cstdint>", "<type_traits>"]),

    [ByteSwap] = new("""
      template <typename T>
      T ply_byteswap(T value) {
        using U = std::make_unsigned_t<T>;
        U u = static_cast<U>(value);
        U out = 0;
        for (std::size_t i = 0; i < sizeof(T); ++i)
          out = static_cast<U>((out << 8) | ((u >> (i * 8)) & U{0xFF}));
        return static_cast<T>(out);
      }
      """, ["<cstddef>", "<type_traits>"]),

    // One address and constant indices: g++ and clang++ make one access of the bytes, with a swap for the other byte order (#4691).
    // The throw is a function of its own: with it inside, g++ -O2 calls the access instead of writing it in place (#4714).
    [LoadEndian] = new("""
      [[noreturn]] void ply_throw_load() {
        throw std::out_of_range("index out of range");
      }
      template <typename T, bool Little, std::size_t... I>
      inline T ply_load_bytes(const std::uint8_t* from, std::index_sequence<I...>) {
        using U = std::conditional_t<sizeof(T) == 2, std::uint16_t,
                  std::conditional_t<sizeof(T) == 4, std::uint32_t, std::uint64_t>>;
        const U bits = static_cast<U>((... | (static_cast<U>(from[I]) << ((Little ? I : sizeof(T) - 1 - I) * 8))));
        if constexpr (std::is_floating_point_v<T>) {
          T result{};
          std::memcpy(&result, &bits, sizeof(T));
          return result;
        } else {
          return static_cast<T>(bits);
        }
      }
      template <typename T, bool Little, typename Buf>
      inline T ply_load_endian(const Buf& buf, std::int32_t offset) {
        if (offset < 0 || static_cast<std::size_t>(offset) + sizeof(T) > buf.size())
          ply_throw_load();
        return ply_load_bytes<T, Little>(buf.data() + offset, std::make_index_sequence<sizeof(T)>{});
      }
      """, ["<cstddef>", "<cstdint>", "<cstring>", "<stdexcept>", "<type_traits>", "<utility>"]),

    [StoreEndian] = new("""
      [[noreturn]] void ply_throw_store() {
        throw std::out_of_range("index out of range");
      }
      template <bool Little, typename U, std::size_t... I>
      inline void ply_store_bytes(std::uint8_t* to, U bits, std::index_sequence<I...>) {
        ((to[I] = static_cast<std::uint8_t>(bits >> ((Little ? I : sizeof(U) - 1 - I) * 8))), ...);
      }
      template <typename T, bool Little, typename Buf>
      inline void ply_store_endian(Buf&& buf, std::int32_t offset, T value) {
        if (offset < 0 || static_cast<std::size_t>(offset) + sizeof(T) > buf.size())
          ply_throw_store();
        using U = std::conditional_t<sizeof(T) == 2, std::uint16_t,
                  std::conditional_t<sizeof(T) == 4, std::uint32_t, std::uint64_t>>;
        U bits = 0;
        if constexpr (std::is_floating_point_v<T>)
          std::memcpy(&bits, &value, sizeof(T));
        else
          bits = static_cast<U>(value);
        ply_store_bytes<Little>(buf.data() + offset, bits, std::make_index_sequence<sizeof(T)>{});
      }
      """, ["<cstddef>", "<cstdint>", "<cstring>", "<stdexcept>", "<type_traits>", "<utility>"]),

    // An access outside of a view is an argument out of range, one outside of an array an index (#4694).
    [LoadView] = new("""
      template <typename T, bool Little, typename View>
      T ply_load_view(const View& view, std::int32_t offset) {
        if (offset < 0 || static_cast<std::size_t>(offset) + sizeof(T) > view.size())
          throw std::out_of_range("slice out of range");
        return ply_load_endian<T, Little>(view, offset);
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>"]),

    [StoreView] = new("""
      template <typename T, bool Little, typename View>
      void ply_store_view(const View& view, std::int32_t offset, T value) {
        if (offset < 0 || static_cast<std::size_t>(offset) + sizeof(T) > view.size())
          throw std::out_of_range("slice out of range");
        ply_store_endian<T, Little>(view, offset, value);
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>"]),

    [NewArray] = new("""
      template <typename T>
      std::vector<T> ply_new_array(std::int32_t length) {
        if (length < 0)
          throw std::overflow_error("negative array length");
        return std::vector<T>(static_cast<std::size_t>(length));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<vector>"]),

    [FilledArray] = new("""
      template <typename T>
      std::vector<T> ply_filled_array(std::int32_t length, const T& value) {
        if (length < 0)
          throw std::overflow_error("negative array length");
        return std::vector<T>(static_cast<std::size_t>(length), value);
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<vector>"]),

    [FilledFrame] = new("""
      template <typename A>
      A ply_filled_frame(const typename A::value_type& value) {
        A filled{};
        filled.fill(value);
        return filled;
      }
      """, ["<array>"]),

    [ArrayAt] = new("""
      [[noreturn]] void ply_throw_index() {
        throw std::out_of_range("index out of range");
      }
      template <typename C>
      inline auto ply_at(C& arr, std::int32_t index) -> decltype(arr[static_cast<std::size_t>(0)]) {
        if (index < 0 || static_cast<std::size_t>(index) >= arr.size())
          ply_throw_index();
        return arr[static_cast<std::size_t>(index)];
      }
      template <typename C>
      inline auto ply_at(const C& arr, std::int32_t index) -> decltype(arr[static_cast<std::size_t>(0)]) {
        if (index < 0 || static_cast<std::size_t>(index) >= arr.size())
          ply_throw_index();
        return arr[static_cast<std::size_t>(index)];
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>"]),

    [ArrayCopy] = new("""
      template <typename T>
      void ply_array_copy(const std::vector<T>& src, std::int32_t src_idx, std::vector<T>& dst, std::int32_t dst_idx, std::int32_t length) {
        if (length < 0 || src_idx < 0 || dst_idx < 0 ||
            static_cast<std::size_t>(src_idx) + static_cast<std::size_t>(length) > src.size() ||
            static_cast<std::size_t>(dst_idx) + static_cast<std::size_t>(length) > dst.size())
          throw std::out_of_range("index out of range");
        if (length == 0)
          return;
        const auto s0 = static_cast<std::size_t>(src_idx);
        const auto d0 = static_cast<std::size_t>(dst_idx);
        const auto n = static_cast<std::size_t>(length);
        if (&src == &dst && d0 > s0)
          std::copy_backward(src.begin() + static_cast<std::ptrdiff_t>(s0), src.begin() + static_cast<std::ptrdiff_t>(s0 + n), dst.begin() + static_cast<std::ptrdiff_t>(d0 + n));
        else
          std::copy(src.begin() + static_cast<std::ptrdiff_t>(s0), src.begin() + static_cast<std::ptrdiff_t>(s0 + n), dst.begin() + static_cast<std::ptrdiff_t>(d0));
      }
      """, ["<algorithm>", "<cstddef>", "<cstdint>", "<stdexcept>", "<vector>"]),

    [TableCopy] = new("""
      template <typename T, std::size_t N>
      void ply_table_copy(const std::array<T, N>& src, std::int32_t src_idx, std::vector<T>& dst, std::int32_t dst_idx, std::int32_t length) {
        if (length < 0 || src_idx < 0 || dst_idx < 0 ||
            static_cast<std::size_t>(src_idx) + static_cast<std::size_t>(length) > N ||
            static_cast<std::size_t>(dst_idx) + static_cast<std::size_t>(length) > dst.size())
          throw std::out_of_range("index out of range");
        std::copy_n(src.begin() + src_idx, length, dst.begin() + dst_idx);
      }
      """, ["<algorithm>", "<array>", "<cstddef>", "<cstdint>", "<stdexcept>", "<vector>"]),

    [Unwrap] = new("""
      template <typename T>
      T ply_unwrap(const std::optional<T>& opt) {
        if (!opt.has_value())
          throw std::logic_error("missing value");
        return *opt;
      }

      template <typename T>
      std::shared_ptr<T> ply_unwrap(std::shared_ptr<T> held) {
        if (held == nullptr)
          throw std::logic_error("missing value");
        return held;
      }
      """, ["<memory>", "<optional>", "<stdexcept>"]),

    [NonNull] = new("""
      [[noreturn]] void ply_throw_null() {
        throw std::runtime_error("null reference");
      }
      template <typename T>
      inline const std::shared_ptr<T>& ply_nonnull(const std::shared_ptr<T>& ptr) {
        if (!ptr)
          ply_throw_null();
        return ptr;
      }
      """, ["<memory>", "<stdexcept>"]),

    [Deref] = new("""
      [[noreturn]] void ply_throw_absent() {
        throw std::runtime_error("null reference");
      }
      template <typename T>
      inline T& ply_deref(const std::shared_ptr<T>& held) {
        if (held == nullptr)
          ply_throw_absent();
        return *held;
      }
      template <typename T>
      inline const T& ply_deref(const std::optional<T>& held) {
        if (!held.has_value())
          ply_throw_absent();
        return *held;
      }
      template <typename T>
      inline T ply_deref(std::optional<T>&& held) {
        if (!held.has_value())
          ply_throw_absent();
        return *std::move(held);
      }
      """, ["<memory>", "<optional>", "<stdexcept>", "<utility>"]),

    [Cast] = new("""
      template <typename Dst, typename Src>
      std::shared_ptr<Dst> ply_cast(const std::shared_ptr<Src>& ptr) {
        if (!ptr)
          return nullptr;
        auto result = std::dynamic_pointer_cast<Dst>(ptr);
        if (!result)
          throw std::bad_cast();
        return result;
      }
      """, ["<memory>", "<typeinfo>"]),

    [UnionAs] = new("""
      template <std::size_t I, typename V>
      auto ply_union_as(const V& value) {
        if (value.index() != I)
          throw std::bad_cast();
        return std::get<I>(value);
      }
      """, ["<cstddef>", "<typeinfo>", "<variant>"]),

    // Its text is that of the kinds a module uses.
    [PlyVariant] = new("", ["<array>", "<cstddef>", "<cstdint>", "<typeinfo>", "<utility>", "<variant>"]),

    // A class and an interface of one object are at one address then.
    [AnyObject] = new("""
      template <typename T>
      std::shared_ptr<void> ply_any_object(const std::shared_ptr<T>& object) {
        return {object, dynamic_cast<void*>(object.get())};
      }
      """, ["<memory>"]),

    [ScopeGuard] = new("""
      template <typename F>
      struct PlyScopeGuard {
        F fn;
        explicit PlyScopeGuard(F f) : fn(std::move(f)) {}
        ~PlyScopeGuard() noexcept(false) { fn(); }
        PlyScopeGuard(const PlyScopeGuard&) = delete;
        PlyScopeGuard& operator=(const PlyScopeGuard&) = delete;
      };
      template <typename F>
      PlyScopeGuard<F> ply_finally(F f) { return PlyScopeGuard<F>(std::move(f)); }
      """, ["<utility>"]),

    // A destructor must not throw while an exception unwinds the stack: a handler runs the block then (#4171).
    [ThrowingGuard] = new("""
      template <typename F>
      struct PlyThrowingGuard {
        F fn;
        bool is_armed = true;
        explicit PlyThrowingGuard(F f) : fn(std::move(f)) {}
        ~PlyThrowingGuard() noexcept(false) { if (is_armed) fn(); }
        void run() { is_armed = false; fn(); }
        PlyThrowingGuard(const PlyThrowingGuard&) = delete;
        PlyThrowingGuard& operator=(const PlyThrowingGuard&) = delete;
      };
      template <typename F>
      PlyThrowingGuard<F> ply_finally_throwing(F f) { return PlyThrowingGuard<F>(std::move(f)); }
      """, ["<utility>"]),

    [StrCodeUnitAt] = new("""
      std::uint16_t ply_str_at(const std::string& s, std::int32_t index) {
        if (index < 0 || static_cast<std::size_t>(index) >= s.size())
          throw std::out_of_range("index out of range");
        return static_cast<std::uint16_t>(static_cast<unsigned char>(s[static_cast<std::size_t>(index)]));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]),

    [CodePointAt] = CodePointAtSpec,
    [CodePointUnits] = CodePointUnitsSpec,
    [StrFromCodeUnits] = new("""
      std::string ply_str_from_units(const std::vector<std::uint16_t>& units, std::int32_t start, std::int32_t length) {
        if (start < 0 || length < 0 || static_cast<std::size_t>(start) + static_cast<std::size_t>(length) > units.size())
          throw std::out_of_range("index out of range");
        std::string out;
        out.reserve(static_cast<std::size_t>(length));
        for (std::int32_t i = 0; i < length; ++i)
          out.push_back(static_cast<char>(units[static_cast<std::size_t>(start + i)] & 0xFFu));
        return out;
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>", "<vector>"]),

    [StrOfCodeUnits] = new("""
      std::string ply_str_of_units(const std::vector<std::uint16_t>& units) {
        std::string out;
        out.reserve(units.size());
        for (const std::uint16_t unit : units)
          out.push_back(static_cast<char>(unit & 0xFFu));
        return out;
      }
      """, ["<cstdint>", "<string>", "<vector>"]),

    [StrToCodeUnits] = new("""
      std::vector<std::uint16_t> ply_str_to_units(const std::string& s) {
        std::vector<std::uint16_t> out;
        out.reserve(s.size());
        for (char c : s)
          out.push_back(static_cast<std::uint16_t>(static_cast<unsigned char>(c)));
        return out;
      }
      """, ["<cstdint>", "<string>", "<vector>"]),

    [StrRepeat] = new("""
      std::string ply_str_repeat(const std::string& s, std::int32_t count) {
        if (count < 0)
          throw std::overflow_error("negative repeat count");
        std::string out;
        out.reserve(s.size() * static_cast<std::size_t>(count));
        for (std::int32_t i = 0; i < count; ++i)
          out.append(s);
        return out;
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]),

    [StrSubstring] = new("""
      std::string ply_str_sub(const std::string& s, std::int32_t start, std::int32_t length) {
        if (start < 0 || length < 0 || static_cast<std::size_t>(start) + static_cast<std::size_t>(length) > s.size())
          throw std::out_of_range("index out of range");
        return s.substr(static_cast<std::size_t>(start), static_cast<std::size_t>(length));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]),

    // A part of a text that lives until it is read (#4675).
    [StrView] = new("""
      std::string_view ply_str_view(std::string_view s, std::int32_t start, std::int32_t length) {
        if (start < 0 || length < 0 || static_cast<std::size_t>(start) + static_cast<std::size_t>(length) > s.size())
          throw std::out_of_range("index out of range");
        return s.substr(static_cast<std::size_t>(start), static_cast<std::size_t>(length));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string_view>"]),

    [StrCompare] = new("""
      std::int32_t ply_str_cmp(const std::string& a, const std::string& b) {
        const int c = a.compare(b);
        return c < 0 ? -1 : (c > 0 ? 1 : 0);
      }
      """, ["<cstdint>", "<string>"]),

    [StrIndexOf] = new("""
      std::int32_t ply_str_index_of(const std::string& s, const std::string& needle, std::int32_t from) {
        if (from < 0 || static_cast<std::size_t>(from) > s.size())
          throw std::out_of_range("index out of range");
        const auto pos = s.find(needle, static_cast<std::size_t>(from));
        return pos == std::string::npos ? -1 : static_cast<std::int32_t>(pos);
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]),

    [UnitIndexOf] = new("""
      std::int32_t ply_unit_index_of(const std::string& s, char unit, std::int32_t from) {
        if (from < 0 || static_cast<std::size_t>(from) > s.size())
          throw std::out_of_range("index out of range");
        const auto pos = s.find(unit, static_cast<std::size_t>(from));
        return pos == std::string::npos ? -1 : static_cast<std::int32_t>(pos);
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]),

    [UnitLastIndexOf] = new("""
      std::int32_t ply_unit_last_index_of(const std::string& s, char unit, std::int32_t from) {
        if (from < 0 || static_cast<std::size_t>(from) > s.size())
          throw std::out_of_range("index out of range");
        const auto pos = s.rfind(unit, static_cast<std::size_t>(from));
        return pos == std::string::npos ? -1 : static_cast<std::int32_t>(pos);
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]),

    [StrLastIndexOf] = new("""
      std::int32_t ply_str_last_index_of(const std::string& s, const std::string& needle, std::int32_t from) {
        if (from < 0 || static_cast<std::size_t>(from) > s.size())
          throw std::out_of_range("index out of range");
        if (needle.size() > s.size())
          return -1;
        const auto pos = s.rfind(needle, static_cast<std::size_t>(from));
        return pos == std::string::npos ? -1 : static_cast<std::int32_t>(pos);
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<string>"]),

    [StrStartsWith] = new("""
      bool ply_str_starts_with(const std::string& s, const std::string& prefix) {
        return s.size() >= prefix.size() && s.compare(0, prefix.size(), prefix) == 0;
      }
      """, ["<string>"]),

    [StrEndsWith] = new("""
      bool ply_str_ends_with(const std::string& s, const std::string& suffix) {
        return s.size() >= suffix.size() && s.compare(s.size() - suffix.size(), suffix.size(), suffix) == 0;
      }
      """, ["<string>"]),

    [StrReplaceAll] = new("""
      std::string ply_str_replace_all(const std::string& s, const std::string& needle, const std::string& replacement) {
        if (needle.empty())
          throw std::invalid_argument("empty needle");
        std::string out;
        std::size_t pos = 0;
        while (true) {
          const auto found = s.find(needle, pos);
          if (found == std::string::npos) {
            out.append(s, pos, std::string::npos);
            break;
          }
          out.append(s, pos, found - pos);
          out.append(replacement);
          pos = found + needle.size();
        }
        return out;
      }
      """, ["<cstddef>", "<stdexcept>", "<string>"]),

    [StrReplaceFirst] = new("""
      std::string ply_str_replace_first(const std::string& s, const std::string& needle, const std::string& replacement) {
        const auto found = s.find(needle);
        if (found == std::string::npos)
          return s;
        std::string out = s;
        out.replace(found, needle.size(), replacement);
        return out;
      }
      """, ["<string>"]),

    [StrSplit] = new("""
      std::vector<std::string> ply_str_split(const std::string& s, const std::string& sep, std::int32_t limit) {
        std::vector<std::string> parts;
        if (sep.empty()) {
          for (char c : s)
            parts.emplace_back(1, c);
        } else {
          std::size_t pos = 0;
          while (true) {
            const auto found = s.find(sep, pos);
            if (found == std::string::npos) {
              parts.push_back(s.substr(pos));
              break;
            }
            parts.push_back(s.substr(pos, found - pos));
            pos = found + sep.size();
          }
        }
        if (limit >= 0 && static_cast<std::size_t>(limit) < parts.size())
          parts.resize(static_cast<std::size_t>(limit));
        return parts;
      }
      """, ["<cstddef>", "<cstdint>", "<string>", "<vector>"]),

    [StrJoin] = new("""
      template <typename T>
      std::string ply_str_join(const std::string& sep, const std::vector<T>& parts) {
        std::string out;
        for (std::size_t i = 0; i < parts.size(); ++i) {
          if (i > 0)
            out.append(sep);
          if constexpr (std::is_same_v<T, std::string>)
            out.append(parts[i]);
          else if (parts[i].has_value())
            out.append(*parts[i]);
        }
        return out;
      }
      """, ["<cstddef>", "<string>", "<type_traits>", "<vector>"]),

    [StrTrim] = new("""
      std::string ply_str_trim(const std::string& s, std::string_view space, bool trim_start, bool trim_end) {
        const std::size_t first = trim_start ? std::min(s.find_first_not_of(space), s.size()) : 0;
        const std::size_t last = trim_end ? s.find_last_not_of(space) + 1 : s.size();
        return last > first ? s.substr(first, last - first) : std::string();
      }
      """, ["<algorithm>", "<cstddef>", "<string>", "<string_view>"]),

    [StrPad] = new("""
      std::string ply_str_pad(const std::string& s, std::int32_t length, const std::string& filler, bool at_start) {
        if (length <= static_cast<std::int32_t>(s.size()) || filler.empty())
          return s;
        const auto need = static_cast<std::size_t>(length) - s.size();
        std::string pad;
        pad.reserve(need);
        while (pad.size() < need)
          pad.append(filler);
        pad.resize(need);
        return at_start ? (pad + s) : (s + pad);
      }
      """, ["<cstddef>", "<cstdint>", "<string>"]),

    [AllUnits] = new("""
      template <typename Class>
      bool ply_all_units(std::string_view text, std::size_t least, Class in_class) {
        return text.size() >= least && std::all_of(text.begin(), text.end(), in_class);
      }
      """, ["<algorithm>", "<cstddef>", "<string_view>"]),

    [AnyUnit] = new("""
      template <typename Class>
      bool ply_any_unit(std::string_view text, Class in_class) {
        return std::any_of(text.begin(), text.end(), in_class);
      }
      """, ["<algorithm>", "<string_view>"]),

    // Whether the program of a regular expression matches anywhere in the text. All the states the text can be in are
    // walked at once, one unit after the other, so no pattern backtracks: seen[state] is one more than the last position
    // the state was reached at. A program that starts with ^ has ended as soon as no state is left.
    [RegexTest] = new("""
      struct PlyRegexOp {
        enum Kind : std::uint8_t { Match, Start, End, Unit, Jump, Split };
        Kind kind;
        std::uint16_t first;
        std::uint16_t second;
      };

      using PlyUnitSet = std::array<std::uint64_t, 4>;

      template <std::size_t Count, std::size_t Sets>
      bool ply_regex_test(std::string_view text, const std::array<PlyRegexOp, Count>& program, [[maybe_unused]] const std::array<PlyUnitSet, Sets>& units) {
        std::array<std::size_t, Count> states{};
        std::array<std::size_t, Count> next{};
        std::array<std::size_t, Count> seen{};
        std::size_t moved = 0;
        for (std::size_t at = 0;; ++at) {
          std::size_t depth = 0;
          const auto reach = [&](std::size_t state) {
            if (seen[state] == at + 1)
              return;
            seen[state] = at + 1;
            states[depth++] = state;
          };
          for (std::size_t i = 0; i < moved; ++i)
            reach(next[i]);
          reach(0);
          moved = 0;
          for (std::size_t i = 0; i < depth; ++i) {
            const std::size_t state = states[i];
            const PlyRegexOp& op = program[state];
            switch (op.kind) {
              case PlyRegexOp::Match:
                return true;
              case PlyRegexOp::Start:
                if (at == 0)
                  reach(state + 1);
                break;
              case PlyRegexOp::End:
                if (at == text.size())
                  reach(state + 1);
                break;
              case PlyRegexOp::Unit:
                if constexpr (Sets > 0) {
                  if (at < text.size()) {
                    const auto unit = static_cast<unsigned char>(text[at]);
                    if (((units[op.first][unit >> 6] >> (unit & 63)) & 1) != 0)
                      next[moved++] = state + 1;
                  }
                }
                break;
              case PlyRegexOp::Jump:
                reach(op.first);
                break;
              case PlyRegexOp::Split:
                reach(op.first);
                reach(op.second);
                break;
            }
          }
          if (at == text.size() || (moved == 0 && program[0].kind == PlyRegexOp::Start))
            return false;
        }
      }
      """, ["<array>", "<cstddef>", "<cstdint>", "<string_view>"]),

    [ListRemoveLast] = new("""
      template <typename T>
      std::optional<T> ply_list_pop(std::vector<T>& list) {
        if (list.empty())
          return std::nullopt;
        T value = std::move(list.back());
        list.pop_back();
        return value;
      }
      """, ["<optional>", "<utility>", "<vector>"]),

    [ListInsert] = new("""
      template <typename T>
      void ply_list_insert(std::vector<T>& list, std::int32_t index, T value) {
        if (index < 0 || static_cast<std::size_t>(index) > list.size())
          throw std::out_of_range("index out of range");
        list.insert(list.begin() + static_cast<std::ptrdiff_t>(index), std::move(value));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<utility>", "<vector>"]),

    [ListRemoveAt] = new("""
      template <typename T>
      void ply_list_remove_at(std::vector<T>& list, std::int32_t index) {
        if (index < 0 || static_cast<std::size_t>(index) >= list.size())
          throw std::out_of_range("index out of range");
        list.erase(list.begin() + static_cast<std::ptrdiff_t>(index));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<vector>"]),

    // Numbers, optional ones and objects as Equals compares them: a NaN is a NaN, an object is what its fields are.
    [ValueEquals] = new("""
      template <typename T>
      bool ply_equals(const T& left, const T& right) {
        if constexpr (std::is_floating_point_v<T>)
          return left == right || (std::isnan(left) && std::isnan(right));
        else if constexpr (std::is_constructible_v<bool, T>)
          return left == right || (left && right && ply_equals(*left, *right));
        else
          return left == right;
      }
      """, ["<cmath>", "<type_traits>"]),

    [ListIndexOf] = new("""
      template <typename List, typename T>
      std::int32_t ply_list_index_of(const List& list, const T& value) {
        const auto at = std::find(list.begin(), list.end(), value);
        return at == list.end() ? -1 : static_cast<std::int32_t>(at - list.begin());
      }
      """, ["<algorithm>", "<cstdint>"]),

    [ListIndexOfEquals] = new("""
      template <typename List, typename T>
      std::int32_t ply_list_index_of_equals(const List& list, const T& value) {
        const auto at = std::find_if(list.begin(), list.end(), [&](const T& element) { return ply_equals(element, value); });
        return at == list.end() ? -1 : static_cast<std::int32_t>(at - list.begin());
      }
      """, ["<algorithm>", "<cstdint>"]),

    [GenericCompare] = new("""
      template <typename T>
      std::int32_t ply_compare(const T& a, const T& b) {
        if constexpr (std::is_floating_point_v<T>) {
          if (a < b) return -1;
          if (a > b) return 1;
          if (a == b) return 0;
          return std::isnan(a) ? (std::isnan(b) ? 0 : -1) : 1;
        } else if constexpr (std::is_same_v<T, std::string>) {
          const int c = a.compare(b);
          return c < 0 ? -1 : (c > 0 ? 1 : 0);
        } else if constexpr (std::is_same_v<T, std::optional<std::string>>) {
          if (!a.has_value()) return b.has_value() ? -1 : 0;
          if (!b.has_value()) return 1;
          const int c = a->compare(*b);
          return c < 0 ? -1 : (c > 0 ? 1 : 0);
        } else if constexpr (std::is_integral_v<T> && !std::is_same_v<T, bool> && sizeof(T) < 4) {
          return static_cast<std::int32_t>(a) - static_cast<std::int32_t>(b);
        } else {
          return a < b ? -1 : (a > b ? 1 : 0);
        }
      }
      """, ["<cmath>", "<cstdint>", "<optional>", "<string>", "<type_traits>"]),

    [FormatFloat] = new("""
      template <typename T, bool DotNet>
      std::string ply_format_float(T value) {
        if (std::isnan(value))
          return "NaN";
        if (std::isinf(value))
          return value < T{0} ? "-Infinity" : "Infinity";
        if (value == T{0})
          return (DotNet && std::signbit(value)) ? "-0" : "0";
        // The shortest digits that read back, d.ddde-xx, laid out as the language does.
        constexpr int first_large = !DotNet ? 21 : std::is_same_v<T, float> ? 9 : 17;
        constexpr int last_small = DotNet ? -5 : -7;
        char text[32];
        const char* const end = std::to_chars(text, text + sizeof(text), value, std::chars_format::scientific).ptr;
        const char* const first = text[0] == '-' ? text + 1 : text;
        const char* const mark = std::find(first, end, 'e');
        std::string digits(1, *first);
        if (mark - first > 2)
          digits.append(first + 2, mark);
        int exponent = 0;
        std::from_chars(mark + 2, end, exponent);
        const std::size_t size = static_cast<std::size_t>(exponent);
        const bool small = mark[1] == '-';
        std::string out(first == text ? "" : "-");
        if (small ? -exponent <= last_small : exponent >= first_large) {
          out += digits[0];
          if (digits.size() > 1)
            out.append(1, '.').append(digits, 1);
          out.append(1, DotNet ? 'E' : 'e').append(1, mark[1]);
          if (DotNet && exponent < 10)
            out += '0';
          return out + std::to_string(exponent);
        }
        if (small)
          return out.append("0.").append(size - 1, '0').append(digits);
        if (digits.size() <= size + 1)
          return out.append(digits).append(size + 1 - digits.size(), '0');
        return out.append(digits, 0, size + 1).append(1, '.').append(digits, size + 1);
      }
      """, ["<algorithm>", "<charconv>", "<cmath>", "<cstddef>", "<string>", "<type_traits>"]),

    [ToFixed] = new("""
      std::string ply_to_fixed(double value, int digits) {
        if (!(std::abs(value) < 1e21))
          return ply_format_float<double, false>(value);
        char text[128];
        char* const end = std::to_chars(text, text + sizeof(text), value == 0 ? 0.0 : value, std::chars_format::fixed, digits).ptr;
        // Halfway between two texts std::to_chars takes the even digit, ECMA-262 the larger magnitude.
        if (std::fmod(std::ldexp(std::abs(value), digits + 1), 4.0) == 1.0)
          ++end[-1];
        return std::string(text, end);
      }
      """, ["<charconv>", "<cmath>", "<string>"]),

    [FixedNet] = new("""
      std::string ply_fixed_net(double value, int digits) {
        if (std::isnan(value))
          return "NaN";
        if (std::isinf(value))
          return value < 0 ? "-Infinity" : "Infinity";
        // A sign, the 309 digits of the largest double, the point and 15 digits.
        char text[326];
        return std::string(text, std::to_chars(text, text + sizeof(text), value, std::chars_format::fixed, digits).ptr);
      }
      """, ["<charconv>", "<cmath>", "<string>"]),

    [ToRadix] = new("""
      template <int Radix, std::size_t Digits = 1, bool Upper = false, typename T>
      std::string ply_to_radix(T value) {
        char text[65];
        char* const end = std::to_chars(text, text + sizeof(text), value, Radix).ptr;
        if constexpr (Upper) {
          for (char* at = text; at != end; ++at)
            if (*at >= 'a')
              *at = static_cast<char>(*at - 'a' + 'A');
        }
        std::string out(text, end);
        if constexpr (Digits > 1) {
          const std::size_t sign = out[0] == '-' ? 1 : 0;
          if (out.size() - sign < Digits)
            out.insert(sign, Digits + sign - out.size(), '0');
        }
        return out;
      }
      """, ["<charconv>", "<cstddef>", "<string>"]),

    [ToUtf16] = new("""
      std::u16string ply_to_u16(const std::string& s) {
        std::u16string out;
        out.reserve(s.size());
        std::size_t i = 0;
        while (i < s.size()) {
          const auto b0 = static_cast<unsigned char>(s[i++]);
          std::uint32_t cp = b0;
          if ((b0 & 0xF8u) == 0xF0u && i + 2 < s.size()
              && (static_cast<unsigned char>(s[i]) & 0xC0u) == 0x80u
              && (static_cast<unsigned char>(s[i + 1]) & 0xC0u) == 0x80u
              && (static_cast<unsigned char>(s[i + 2]) & 0xC0u) == 0x80u) {
            cp = ((b0 & 0x07u) << 18) | ((static_cast<unsigned char>(s[i]) & 0x3Fu) << 12) | ((static_cast<unsigned char>(s[i + 1]) & 0x3Fu) << 6) | (static_cast<unsigned char>(s[i + 2]) & 0x3Fu);
            i += 3;
          } else if ((b0 & 0xF0u) == 0xE0u && i + 1 < s.size()
              && (static_cast<unsigned char>(s[i]) & 0xC0u) == 0x80u
              && (static_cast<unsigned char>(s[i + 1]) & 0xC0u) == 0x80u) {
            cp = ((b0 & 0x0Fu) << 12) | ((static_cast<unsigned char>(s[i]) & 0x3Fu) << 6) | (static_cast<unsigned char>(s[i + 1]) & 0x3Fu);
            i += 2;
          } else if ((b0 & 0xE0u) == 0xC0u && i < s.size()
              && (static_cast<unsigned char>(s[i]) & 0xC0u) == 0x80u) {
            cp = ((b0 & 0x1Fu) << 6) | (static_cast<unsigned char>(s[i]) & 0x3Fu);
            i += 1;
          }
          if (cp > 0xFFFFu) {
            cp -= 0x10000u;
            out.push_back(static_cast<char16_t>(0xD800u | (cp >> 10)));
            out.push_back(static_cast<char16_t>(0xDC00u | (cp & 0x3FFu)));
          } else {
            out.push_back(static_cast<char16_t>(cp));
          }
        }
        return out;
      }
      """, ["<cstddef>", "<cstdint>", "<string>"]),

    [Widen] = new("""
      std::u16string ply_widen(std::string_view ascii) {
        return std::u16string(ascii.begin(), ascii.end());
      }
      """, ["<string>", "<string_view>"]),

    // UTF-8 of a text; half of a surrogate pair is written as three bytes ply_to_u16 reads back, or as U+FFFD, which every program can read.
    [ToUtf8] = new("""
      template <bool IsExact>
      std::string ply_to_utf8(std::u16string_view text) {
        std::string out;
        out.reserve(text.size());
        for (std::size_t i = 0; i < text.size(); ++i) {
          std::uint32_t point = text[i];
          if ((point & 0xFC00u) == 0xD800u && i + 1 < text.size() && (text[i + 1] & 0xFC00u) == 0xDC00u)
            point = 0x10000u + ((point & 0x3FFu) << 10) + (text[++i] & 0x3FFu);
          else if (!IsExact && (point & 0xF800u) == 0xD800u)
            point = 0xFFFDu;
          if (point < 0x80u) {
            out.push_back(static_cast<char>(point));
            continue;
          }
          const int rest = point < 0x800u ? 1 : point < 0x10000u ? 2 : 3;
          out.push_back(static_cast<char>((0xFF00u >> (rest + 1)) | (point >> (6 * rest))));
          for (int shift = 6 * (rest - 1); shift >= 0; shift -= 6)
            out.push_back(static_cast<char>(0x80u | ((point >> shift) & 0x3Fu)));
        }
        return out;
      }
      """, ["<cstddef>", "<cstdint>", "<string>", "<string_view>"]),

    // A text as a standard stream of a byte per character takes it (#3977).
    [ToBytes] = new("""
      std::string ply_to_bytes(std::u16string_view text) {
        std::string out;
        out.reserve(text.size());
        for (const char16_t unit : text) {
          if (unit > 0xFF)
            throw std::runtime_error("codec can't encode a character above 255");
          out.push_back(static_cast<char>(unit));
        }
        return out;
      }
      """, ["<stdexcept>", "<string>", "<string_view>"]),

    // A text as the parsers of numbers read it, a unit per byte: white space above U+00FF is a no-break space, any other unit there a character of no number.
    [NumberText] = new("""
      std::string ply_number_text(std::u16string_view text, std::u16string_view space) {
        std::string out;
        out.reserve(text.size());
        for (const char16_t unit : text)
          out.push_back(unit <= 0xFF ? static_cast<char>(unit) : space.find(unit) != std::u16string_view::npos ? '\xA0' : '?');
        return out;
      }
      """, ["<string>", "<string_view>"]),

    [PlyTask] = new("""
      template <typename T>
      struct PlyTask {
        std::optional<T> value_{};
        std::exception_ptr error_{};

        static PlyTask from_result(T value) {
          PlyTask task;
          task.value_ = std::move(value);
          return task;
        }

        static PlyTask from_exception(std::exception_ptr err) {
          PlyTask task;
          task.error_ = std::move(err);
          return task;
        }

        T await() const {
          if (this->error_)
            std::rethrow_exception(this->error_);
          return *this->value_;
        }
      };

      template <>
      struct PlyTask<void> {
        std::exception_ptr error_{};

        static PlyTask completed() { return PlyTask{}; }

        static PlyTask from_exception(std::exception_ptr err) {
          PlyTask task;
          task.error_ = std::move(err);
          return task;
        }

        void await() const {
          if (this->error_)
            std::rethrow_exception(this->error_);
        }
      };
      """, ["<exception>", "<optional>", "<utility>"]),

    [WhenAll] = new("""
      template <typename T, typename R = std::vector<T>>
      PlyTask<R> ply_when_all_list(std::initializer_list<PlyTask<T>> tasks) {
        std::vector<T> out;
        out.reserve(tasks.size());
        for (const auto& t : tasks) {
          if (t.error_)
            return PlyTask<R>::from_exception(t.error_);
          out.push_back(*t.value_);
        }
        if constexpr (std::is_same_v<R, std::vector<T>>)
          return PlyTask<R>::from_result(std::move(out));
        else
          return PlyTask<R>::from_result(std::make_shared<std::vector<T>>(std::move(out)));
      }

      inline PlyTask<void> ply_when_all_void(std::initializer_list<PlyTask<void>> tasks) {
        for (const auto& t : tasks) {
          if (t.error_)
            return PlyTask<void>::from_exception(t.error_);
        }
        return PlyTask<void>::completed();
      }
      """, ["<initializer_list>", "<memory>", "<type_traits>", "<utility>", "<vector>"]),

    [PlySpan] = new("""
      template <typename T>
      struct PlySpan {
        T* data_ = nullptr;
        std::size_t size_ = 0;

        PlySpan() = default;
        PlySpan(T* data, std::size_t size) : data_(data), size_(size) {}
        template <typename U, typename = std::enable_if_t<std::is_convertible_v<U (*)[], T (*)[]>>>
        PlySpan(std::vector<U>& vec) : data_(vec.data()), size_(vec.size()) {}
        template <typename U, typename = std::enable_if_t<std::is_convertible_v<const U (*)[], T (*)[]>>>
        PlySpan(const std::vector<U>& vec) : data_(vec.data()), size_(vec.size()) {}
        template <typename U, typename = std::enable_if_t<std::is_convertible_v<U (*)[], T (*)[]>>>
        PlySpan(const PlySpan<U>& other) : data_(other.data()), size_(other.size()) {}

        T* data() const { return this->data_; }
        std::size_t size() const { return this->size_; }
        bool empty() const { return this->size_ == 0; }
        T* begin() const { return this->data_; }
        T* end() const { return this->data_ + this->size_; }
        T& operator[](std::size_t index) const { return this->data_[index]; }
        PlySpan subspan(std::size_t offset, std::size_t count) const { return PlySpan(this->data_ + offset, count); }
      };
      """, ["<cstddef>", "<type_traits>", "<vector>"]),

    // The elements of an array and the array itself, which it shares; a range a caller gives stays the caller's.
    [PlyMemory] = new("""
      template <typename T>
      struct PlyMemory {
        T* data_ = nullptr;
        std::size_t size_ = 0;
        std::shared_ptr<const void> array_;

        PlyMemory() = default;
        template <typename Range, typename = std::enable_if_t<std::is_convertible_v<decltype(std::declval<const Range&>().data()), T*>>>
        PlyMemory(const Range& range) : data_(range.data()), size_(range.size()) {}
        template <typename U, typename = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        PlyMemory(std::vector<U>& range) : data_(range.data()), size_(range.size()) {}
        template <typename U, typename = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        PlyMemory(const PlyMemory<U>& other) : data_(other.data_), size_(other.size_), array_(other.array_) {}
        template <typename U, typename = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        PlyMemory(const std::shared_ptr<std::vector<U>>& array) : data_(array ? array->data() : nullptr), size_(array ? array->size() : 0), array_(array) {}

        T* data() const { return this->data_; }
        std::size_t size() const { return this->size_; }
        bool empty() const { return this->size_ == 0; }
        T* begin() const { return this->data_; }
        T* end() const { return this->data_ + this->size_; }
        PlyMemory subspan(std::size_t offset, std::size_t count) const {
          PlyMemory part(*this);
          part.data_ += offset;
          part.size_ = count;
          return part;
        }
      };
      """, ["<cstddef>", "<memory>", "<type_traits>", "<utility>", "<vector>"]),

    [PlyMap] = new("""
      template <typename K, typename V, bool SlotReuse>
      struct PlyMap {
        struct Entry {
          bool occupied = false;
          K key{};
          V value{};
        };

        std::vector<Entry> entries{};
        std::vector<std::size_t> free_list{};
        std::size_t count_ = 0;

        static bool key_eq(const K& a, const K& b) {
          if constexpr (std::is_floating_point_v<K>)
            return (a == b) || (std::isnan(a) && std::isnan(b));
          else
            return a == b;
        }

        std::size_t find_slot(const K& key) const {
          for (std::size_t i = 0; i < this->entries.size(); ++i)
            if (this->entries[i].occupied && key_eq(this->entries[i].key, key))
              return i;
          return static_cast<std::size_t>(-1);
        }

        std::int32_t count() const { return static_cast<std::int32_t>(this->count_); }

        bool contains_key(const K& key) const { return this->find_slot(key) != static_cast<std::size_t>(-1); }

        V& get(const K& key) {
          const auto slot = this->find_slot(key);
          if (slot == static_cast<std::size_t>(-1))
            throw std::out_of_range("key not found");
          return this->entries[slot].value;
        }

        const V& get(const K& key) const {
          const auto slot = this->find_slot(key);
          if (slot == static_cast<std::size_t>(-1))
            throw std::out_of_range("key not found");
          return this->entries[slot].value;
        }

        std::optional<V> try_get_opt(const K& key) const {
          const auto slot = this->find_slot(key);
          if (slot == static_cast<std::size_t>(-1))
            return std::nullopt;
          return this->entries[slot].value;
        }

        V try_get_ref(const K& key) const {
          const auto slot = this->find_slot(key);
          if (slot == static_cast<std::size_t>(-1))
            return V{};
          return this->entries[slot].value;
        }

        void insert_new(const K& key, V value) {
          if constexpr (SlotReuse) {
            if (!this->free_list.empty()) {
              const auto slot = this->free_list.back();
              this->free_list.pop_back();
              this->entries[slot] = Entry{true, key, std::move(value)};
              ++this->count_;
              return;
            }
          }
          this->entries.push_back(Entry{true, key, std::move(value)});
          ++this->count_;
        }

        void put(const K& key, V value) {
          const auto slot = this->find_slot(key);
          if (slot != static_cast<std::size_t>(-1)) {
            this->entries[slot].value = std::move(value);
            return;
          }
          this->insert_new(key, std::move(value));
        }

        void add(const K& key, V value) {
          if (this->find_slot(key) != static_cast<std::size_t>(-1))
            throw std::invalid_argument("duplicate key");
          this->insert_new(key, std::move(value));
        }

        bool try_add(const K& key, V value) {
          if (this->find_slot(key) != static_cast<std::size_t>(-1))
            return false;
          this->insert_new(key, std::move(value));
          return true;
        }

        bool remove(const K& key) {
          const auto slot = this->find_slot(key);
          if (slot == static_cast<std::size_t>(-1))
            return false;
          this->entries[slot].occupied = false;
          this->entries[slot].key = K{};
          this->entries[slot].value = V{};
          if constexpr (SlotReuse)
            this->free_list.push_back(slot);
          --this->count_;
          return true;
        }

        void clear() {
          this->entries.clear();
          this->free_list.clear();
          this->count_ = 0;
        }
      };
      """, ["<cmath>", "<cstddef>", "<cstdint>", "<optional>", "<stdexcept>", "<type_traits>", "<utility>", "<vector>"]),

    [PlySet] = new("""
      template <typename K, bool SlotReuse>
      struct PlySet {
        struct Entry {
          bool occupied = false;
          K key{};
        };

        std::vector<Entry> entries{};
        std::vector<std::size_t> free_list{};
        std::size_t count_ = 0;

        static bool key_eq(const K& a, const K& b) {
          if constexpr (std::is_floating_point_v<K>)
            return (a == b) || (std::isnan(a) && std::isnan(b));
          else
            return a == b;
        }

        std::size_t find_slot(const K& key) const {
          for (std::size_t i = 0; i < this->entries.size(); ++i)
            if (this->entries[i].occupied && key_eq(this->entries[i].key, key))
              return i;
          return static_cast<std::size_t>(-1);
        }

        std::int32_t count() const { return static_cast<std::int32_t>(this->count_); }

        bool contains(const K& key) const { return this->find_slot(key) != static_cast<std::size_t>(-1); }

        bool add(const K& key) {
          if (this->find_slot(key) != static_cast<std::size_t>(-1))
            return false;
          if constexpr (SlotReuse) {
            if (!this->free_list.empty()) {
              const auto slot = this->free_list.back();
              this->free_list.pop_back();
              this->entries[slot] = Entry{true, key};
              ++this->count_;
              return true;
            }
          }
          this->entries.push_back(Entry{true, key});
          ++this->count_;
          return true;
        }

        bool remove(const K& key) {
          const auto slot = this->find_slot(key);
          if (slot == static_cast<std::size_t>(-1))
            return false;
          this->entries[slot].occupied = false;
          this->entries[slot].key = K{};
          if constexpr (SlotReuse)
            this->free_list.push_back(slot);
          --this->count_;
          return true;
        }

        void clear() {
          this->entries.clear();
          this->free_list.clear();
          this->count_ = 0;
        }
      };
      """, ["<cmath>", "<cstddef>", "<cstdint>", "<type_traits>", "<vector>"]),

    [NonNullFn] = new("""
      template <typename F>
      const F& ply_nonnull_fn(const F& fn) {
        if (!fn)
          throw std::runtime_error("null reference");
        return fn;
      }
      """, ["<stdexcept>"]),

    [ViewOf] = new("""
      template <typename SpanT, typename Src>
      SpanT ply_view_of(Src&& src) {
        using Elem = std::remove_pointer_t<decltype(SpanT{}.data())>;
        return SpanT(const_cast<Elem*>(src.data()), src.size());
      }
      template <typename SpanT, typename Src>
      SpanT ply_view_of(Src&& src, std::int32_t start) {
        if (start < 0 || static_cast<std::size_t>(start) > src.size())
          throw std::out_of_range("slice out of range");
        using Elem = std::remove_pointer_t<decltype(SpanT{}.data())>;
        const auto s = static_cast<std::size_t>(start);
        return SpanT(const_cast<Elem*>(src.data()) + s, src.size() - s);
      }
      template <typename SpanT, typename Src>
      SpanT ply_view_of(Src&& src, std::int32_t start, std::int32_t length) {
        if (start < 0 || length < 0 || static_cast<std::size_t>(start) + static_cast<std::size_t>(length) > src.size())
          throw std::out_of_range("slice out of range");
        using Elem = std::remove_pointer_t<decltype(SpanT{}.data())>;
        return SpanT(const_cast<Elem*>(src.data()) + static_cast<std::size_t>(start), static_cast<std::size_t>(length));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>", "<type_traits>"]),

    [ViewSlice] = new("""
      template <typename SpanT>
      SpanT ply_view_slice(SpanT view, std::int32_t start) {
        if (start < 0 || static_cast<std::size_t>(start) > view.size())
          throw std::out_of_range("slice out of range");
        const auto s = static_cast<std::size_t>(start);
        return view.subspan(s, view.size() - s);
      }
      template <typename SpanT>
      SpanT ply_view_slice(SpanT view, std::int32_t start, std::int32_t length) {
        if (start < 0 || length < 0 || static_cast<std::size_t>(start) + static_cast<std::size_t>(length) > view.size())
          throw std::out_of_range("slice out of range");
        return view.subspan(static_cast<std::size_t>(start), static_cast<std::size_t>(length));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>"]),

    [ToVector] = new("""
      template <typename T, typename View>
      std::vector<T> ply_to_vector(const View& view) {
        return std::vector<T>(view.begin(), view.end());
      }
      """, ["<vector>"]),

    [Fill] = new("""
      template <typename Range, typename T>
      void ply_fill(Range&& range, const T& value) {
        std::fill(range.begin(), range.end(), value);
      }
      """, ["<algorithm>"]),

    [ViewCopy] = new("""
      template <typename SrcSpan, typename DstSpan>
      void ply_view_copy(SrcSpan src, DstSpan dst) {
        if (src.size() > dst.size())
          throw std::invalid_argument("destination too short");
        if (src.size() > 0)
          std::memmove(dst.data(), src.data(), src.size() * sizeof(*src.data()));
      }
      """, ["<cstring>", "<stdexcept>"]),

    [ViewTryCopy] = new("""
      template <typename SrcSpan, typename DstSpan>
      bool ply_view_try_copy(SrcSpan src, DstSpan dst) {
        if (src.size() > dst.size())
          return false;
        if (src.size() > 0)
          std::memmove(dst.data(), src.data(), src.size() * sizeof(*src.data()));
        return true;
      }
      """, ["<cstring>"]),

    [ViewEqual] = new("""
      template <typename LeftSpan, typename RightSpan>
      bool ply_view_equal(LeftSpan a, RightSpan b) {
        if (a.size() != b.size())
          return false;
        for (std::size_t i = 0; i < a.size(); ++i) {
          using E = std::decay_t<decltype(a[i])>;
          if constexpr (std::is_floating_point_v<E>) {
            if (!(a[i] == b[i] || (std::isnan(a[i]) && std::isnan(b[i]))))
              return false;
          } else {
            if (a[i] != b[i])
              return false;
          }
        }
        return true;
      }
      """, ["<cmath>", "<cstddef>", "<type_traits>"]),

    [ViewReinterpret] = new("""
      template <typename DstSpan, typename SrcSpan>
      DstSpan ply_view_reinterpret(SrcSpan src) {
        using DstElem = std::remove_pointer_t<decltype(DstSpan{}.data())>;
        using SrcElem = std::remove_pointer_t<decltype(src.data())>;
        const std::size_t total_bytes = src.size() * sizeof(SrcElem);
        return DstSpan(reinterpret_cast<DstElem*>(src.data()), total_bytes / sizeof(DstElem));
      }
      """, ["<cstddef>", "<type_traits>"]),

    [Pin] = new("""
      template <typename T, typename Src>
      T* ply_pin(Src&& src) {
        return src.empty() ? nullptr : const_cast<T*>(src.data());
      }
      template <typename T, typename Src>
      T* ply_pin(Src&& src, std::int32_t index) {
        if (index < 0 || static_cast<std::size_t>(index) >= src.size())
          throw std::out_of_range("index out of range");
        return const_cast<T*>(src.data() + static_cast<std::size_t>(index));
      }
      """, ["<cstddef>", "<cstdint>", "<stdexcept>"]),

    [PtrLoad] = new("""
      template <typename T>
      T ply_ptr_load(const T* ptr) {
        if (ptr == nullptr)
          throw std::runtime_error("null reference");
        return *ptr;
      }
      """, ["<stdexcept>"]),

    [PtrStore] = new("""
      template <typename T>
      void ply_ptr_store(T* ptr, T value) {
        if (ptr == nullptr)
          throw std::runtime_error("null reference");
        *ptr = value;
      }
      """, ["<stdexcept>"]),

    [PtrAdd] = new("""
      template <typename T>
      T* ply_ptr_add(T* ptr, std::int32_t offset) {
        return offset == 0 ? ptr : ptr + static_cast<std::ptrdiff_t>(offset);
      }
      """, ["<cstddef>", "<cstdint>"]),

    [Pext] = new("""
      template <typename T>
      T ply_pext(T source, T mask) {
        using U = std::make_unsigned_t<T>;
        const U src = static_cast<U>(source);
        U m = static_cast<U>(mask);
        U res = 0;
        U bit = 1;
        while (m != 0) {
          const U lsb = m & static_cast<U>(U{0} - m);
          if ((src & lsb) != 0)
            res |= bit;
          m ^= lsb;
          bit <<= 1;
        }
        return static_cast<T>(res);
      }
      """, ["<type_traits>"]),

    [Pdep] = new("""
      template <typename T>
      T ply_pdep(T source, T mask) {
        using U = std::make_unsigned_t<T>;
        U src = static_cast<U>(source);
        U m = static_cast<U>(mask);
        U res = 0;
        while (m != 0) {
          const U lsb = m & static_cast<U>(U{0} - m);
          if ((src & U{1}) != 0)
            res |= lsb;
          m ^= lsb;
          src >>= 1;
        }
        return static_cast<T>(res);
      }
      """, ["<type_traits>"]),

    [ListRemoveLastRef] = new("""
      template <typename T>
      T ply_list_pop_ref(std::vector<T>& list) {
        if (list.empty())
          return nullptr;
        T value = std::move(list.back());
        list.pop_back();
        return value;
      }
      """, ["<utility>", "<vector>"]),

    [HostRandom] = new("""
      double ply_random() {
        thread_local std::mt19937_64 engine = [] {
          std::random_device source;
          std::seed_seq seed{source(), source(), source(), source(), source(), source(), source(), source()};
          return std::mt19937_64(seed);
        }();
        return static_cast<double>(engine() >> 11) * 0x1.0p-53;
      }
      """, ["<random>"]),

    [HostSecureBytes] = new("""
      std::vector<std::uint8_t> ply_secure_bytes(std::int32_t count) {
        if (count < 0)
          throw std::overflow_error("integer overflow");
        std::vector<std::uint8_t> bytes(static_cast<std::size_t>(count));
        std::random_device source;
        for (std::size_t i = 0; i < bytes.size();)
          for (std::uint32_t drawn = source(), left = 4; left != 0 && i < bytes.size(); --left, drawn >>= 8)
            bytes[i++] = static_cast<std::uint8_t>(drawn);
        return bytes;
      }
      """, ["<cstddef>", "<cstdint>", "<random>", "<stdexcept>", "<vector>"]),

    [HostWallClock] = new("""
      std::int64_t ply_wall_clock() {
        return std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
      }
      """, ["<chrono>", "<cstdint>"]),

    [HostMonotonicClock] = new("""
      std::int64_t ply_monotonic_clock() {
        return std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch()).count();
      }
      """, ["<chrono>", "<cstdint>"])
  };

  /// <summary>The code of <see cref="ArrayAt"/> for a module with an index of 64 bits: as a number without a sign one below 0 is past every length.</summary>
  public static string WideArrayAt { get; } = _specs[ArrayAt].Code.Replace("std::int32_t index", "std::int64_t index", StringComparison.Ordinal)
    .Replace("index < 0 || static_cast<std::size_t>(index) >=", "static_cast<std::uint64_t>(index) >=", StringComparison.Ordinal);

  /// <summary>Returns the helper specification for a helper name.</summary>
  /// <summary>The definition of a helper.</summary>
  /// <param name="name">Its name.</param>
  /// <param name="isWide">Whether the strings of the module are <c>std::u16string</c>.</param>
  public static HelperSpec Get(string name, bool isWide = false) => name == ListItem ? ListItemSpec(_specs[ArrayAt]) : isWide ? Wide(name, _specs[name]) : _specs[name];

}
