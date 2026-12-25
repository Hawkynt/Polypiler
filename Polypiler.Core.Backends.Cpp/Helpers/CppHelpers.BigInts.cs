// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.Cpp;

internal static partial class CppHelpers {

  /// <summary>The arbitrary-precision integer of the IR (<c>IrBigInts</c>), a type C++ has none for (#3239).</summary>
  public const string PlyBigInt = "PlyBigInt";

  /// <summary>
  /// The type of <see cref="PlyBigInt"/>: a value, so that a copy never shares its digits, with the operators
  /// of C++'s own integers. The algorithms are converted from num-bigint 0.5.1 (MIT,
  /// THIRD-PARTY-NOTICE.num-bigint.txt beside this file): the carries of <c>biguint/addition.rs</c> and
  /// <c>biguint/subtraction.rs</c>, the schoolbook multiplication of <c>biguint/multiplication.rs</c>, Knuth's
  /// algorithm D of <c>biguint/division.rs</c>, the shifts of <c>biguint/shift.rs</c> and the two's complement
  /// bit operations of <c>bigint/bits.rs</c>. Division and remainder truncate, a right shift rounds down, a
  /// conversion to a fixed width keeps the low bits or throws, the one to <c>double</c> rounds to nearest.
  /// </summary>
  private const string BigIntSource = """
    // An integer of any magnitude: its sign and the 32-bit digits of its magnitude, the least significant first
    // and no zero digit at the top; zero has no digits and is not negative. Converted from num-bigint
    // (https://github.com/rust-num/num-bigint), Copyright (c) 2014 The Rust Project Developers, under the MIT licence.
    struct PlyBigInt {
      using Digits = std::vector<std::uint32_t>;

      bool negative = false;
      Digits magnitude{};

      PlyBigInt() = default;

      PlyBigInt(bool is_negative, Digits digits) : negative(is_negative), magnitude(std::move(digits)) {
        while (!this->magnitude.empty() && this->magnitude.back() == 0)
          this->magnitude.pop_back();
        if (this->magnitude.empty())
          this->negative = false;
      }

      template <typename T, typename = std::enable_if_t<std::is_integral_v<T>>>
      explicit PlyBigInt(T value) {
        auto rest = static_cast<std::uint64_t>(value);
        if constexpr (std::is_signed_v<T>) {
          if (value < 0) {
            this->negative = true;
            rest = std::uint64_t{0} - rest;
          }
        }
        for (; rest != 0; rest >>= 32)
          this->magnitude.push_back(static_cast<std::uint32_t>(rest));
      }

      // The number truncated towards zero, exactly.
      static PlyBigInt of_double(double number) {
        if (!std::isfinite(number))
          throw std::overflow_error("integer overflow");
        int exponent = 0;
        const double fraction = std::frexp(std::trunc(std::fabs(number)), &exponent);
        const PlyBigInt mantissa(static_cast<std::uint64_t>(std::ldexp(fraction, 53)));
        return PlyBigInt(number < 0, mantissa.shifted(std::int64_t{exponent} - 53).magnitude);
      }

      PlyBigInt operator+(const PlyBigInt& other) const { return this->plus(other, other.negative); }

      PlyBigInt operator-(const PlyBigInt& other) const { return this->plus(other, !other.negative); }

      PlyBigInt operator-() const { return PlyBigInt(!this->negative, this->magnitude); }

      PlyBigInt operator~() const { return -*this - PlyBigInt(1); }

      PlyBigInt operator*(const PlyBigInt& other) const {
        const Digits& a = this->magnitude;
        const Digits& b = other.magnitude;
        Digits product(a.size() + b.size());
        for (std::size_t i = 0; i < a.size(); ++i) {
          std::uint64_t carry = 0;
          for (std::size_t j = 0; j < b.size(); ++j) {
            carry += product[i + j] + std::uint64_t{a[i]} * b[j];
            product[i + j] = static_cast<std::uint32_t>(carry);
            carry >>= 32;
          }
          product[i + b.size()] = static_cast<std::uint32_t>(carry);
        }
        return PlyBigInt(this->negative != other.negative, std::move(product));
      }

      PlyBigInt operator/(const PlyBigInt& other) const {
        Digits rest;
        return PlyBigInt(this->negative != other.negative, divide(this->magnitude, other.magnitude, rest));
      }

      PlyBigInt operator%(const PlyBigInt& other) const {
        Digits rest;
        divide(this->magnitude, other.magnitude, rest);
        return PlyBigInt(this->negative, std::move(rest));
      }

      PlyBigInt operator&(const PlyBigInt& other) const {
        return this->bitwise(other, [](std::uint32_t a, std::uint32_t b) { return a & b; });
      }

      PlyBigInt operator|(const PlyBigInt& other) const {
        return this->bitwise(other, [](std::uint32_t a, std::uint32_t b) { return a | b; });
      }

      PlyBigInt operator^(const PlyBigInt& other) const {
        return this->bitwise(other, [](std::uint32_t a, std::uint32_t b) { return a ^ b; });
      }

      PlyBigInt operator<<(std::int32_t count) const { return this->shifted(count); }

      PlyBigInt operator>>(std::int32_t count) const { return this->shifted(-std::int64_t{count}); }

      bool operator==(const PlyBigInt& other) const {
        return this->negative == other.negative && this->magnitude == other.magnitude;
      }

      bool operator!=(const PlyBigInt& other) const { return !(*this == other); }

      bool operator<(const PlyBigInt& other) const {
        if (this->negative != other.negative)
          return this->negative;
        return this->negative ? less(other.magnitude, this->magnitude) : less(this->magnitude, other.magnitude);
      }

      bool operator>(const PlyBigInt& other) const { return other < *this; }

      bool operator<=(const PlyBigInt& other) const { return !(other < *this); }

      bool operator>=(const PlyBigInt& other) const { return !(*this < other); }

      // The value modulo 2^64.
      std::uint64_t low() const {
        std::uint64_t value = this->magnitude.empty() ? 0 : this->magnitude[0];
        if (this->magnitude.size() > 1)
          value |= std::uint64_t{this->magnitude[1]} << 32;
        return this->negative ? std::uint64_t{0} - value : value;
      }

      template <typename T>
      T fit() const {
        const std::uint64_t bits = this->low();
        const T value = static_cast<T>(bits);
        bool fits = this->magnitude.size() <= 2 && static_cast<std::uint64_t>(value) == bits;
        if constexpr (std::is_signed_v<T>)
          fits = fits && (value < 0) == this->negative;
        else
          fits = fits && !this->negative;
        if (!fits)
          throw std::overflow_error("integer overflow");
        return value;
      }

      // The nearest number, ties to even: the top 64 bits, the lowest of them set where one behind it was.
      double to_double() const {
        const Digits& digits = this->magnitude;
        if (digits.empty())
          return 0.0;
        const std::size_t bits = digits.size() * 32 - static_cast<std::size_t>(leading_zeros(digits.back()));
        const std::size_t cut = bits > 64 ? bits - 64 : 0;
        std::uint64_t kept = PlyBigInt(false, drop_bits(digits, cut)).low();
        bool dropped = (digits[cut / 32] & ((std::uint32_t{1} << (cut % 32)) - 1)) != 0;
        for (std::size_t i = 0; i < cut / 32; ++i)
          dropped = dropped || digits[i] != 0;
        if (dropped)
          kept |= 1;
        const double value = std::ldexp(static_cast<double>(kept), cut < 1024 ? static_cast<int>(cut) : 1024);
        return this->negative ? -value : value;
      }

    private:
      static bool less(const Digits& a, const Digits& b) {
        if (a.size() != b.size())
          return a.size() < b.size();
        for (std::size_t i = a.size(); i-- > 0;)
          if (a[i] != b[i])
            return a[i] < b[i];
        return false;
      }

      static int leading_zeros(std::uint32_t digit) {
        int count = 0;
        for (; (digit & 0x80000000U) == 0; digit <<= 1)
          ++count;
        return count;
      }

      static Digits add(const Digits& a, const Digits& b) {
        const Digits& longer = a.size() < b.size() ? b : a;
        const Digits& shorter = a.size() < b.size() ? a : b;
        Digits sum;
        sum.reserve(longer.size() + 1);
        std::uint64_t carry = 0;
        for (std::size_t i = 0; i < longer.size(); ++i) {
          carry += std::uint64_t{longer[i]} + (i < shorter.size() ? shorter[i] : 0);
          sum.push_back(static_cast<std::uint32_t>(carry));
          carry >>= 32;
        }
        sum.push_back(static_cast<std::uint32_t>(carry));
        return sum;
      }

      // The difference where a is not below b.
      static Digits subtract(const Digits& a, const Digits& b) {
        Digits difference(a.size());
        std::uint64_t borrow = 0;
        for (std::size_t i = 0; i < a.size(); ++i) {
          const std::uint64_t digit = std::uint64_t{a[i]} - (i < b.size() ? b[i] : 0) - borrow;
          difference[i] = static_cast<std::uint32_t>(digit);
          borrow = digit >> 63;
        }
        return difference;
      }

      PlyBigInt plus(const PlyBigInt& other, bool other_negative) const {
        if (this->negative == other_negative)
          return PlyBigInt(this->negative, add(this->magnitude, other.magnitude));
        return less(this->magnitude, other.magnitude)
          ? PlyBigInt(other_negative, subtract(other.magnitude, this->magnitude))
          : PlyBigInt(this->negative, subtract(this->magnitude, other.magnitude));
      }

      static Digits shift_up(const Digits& digits, int count) {
        Digits shifted;
        shifted.reserve(digits.size() + 1);
        std::uint64_t carry = 0;
        for (const std::uint32_t digit : digits) {
          carry |= std::uint64_t{digit} << count;
          shifted.push_back(static_cast<std::uint32_t>(carry));
          carry >>= 32;
        }
        shifted.push_back(static_cast<std::uint32_t>(carry));
        return shifted;
      }

      static Digits drop_bits(const Digits& digits, std::size_t count) {
        const std::size_t whole = count / 32;
        if (whole >= digits.size())
          return {};
        Digits shifted(digits.size() - whole);
        std::uint64_t higher = 0;
        for (std::size_t i = shifted.size(); i-- > 0;) {
          higher = (higher << 32) | digits[whole + i];
          shifted[i] = static_cast<std::uint32_t>(higher >> (count % 32));
        }
        return shifted;
      }

      PlyBigInt shifted(std::int64_t count) const {
        if (count >= 0) {
          if (this->magnitude.empty())
            return *this;
          Digits digits = shift_up(this->magnitude, static_cast<int>(count % 32));
          digits.insert(digits.begin(), static_cast<std::size_t>(count / 32), 0);
          return PlyBigInt(this->negative, std::move(digits));
        }
        const auto dropped = static_cast<std::size_t>(-count);
        if (!this->negative)
          return PlyBigInt(false, drop_bits(this->magnitude, dropped));
        return PlyBigInt(true, add(drop_bits(subtract(this->magnitude, {1}), dropped), {1}));
      }

      // Knuth's algorithm D: the quotient of two magnitudes, and the rest.
      static Digits divide(const Digits& a, const Digits& b, Digits& rest) {
        if (b.empty())
          throw std::domain_error("divide by zero");
        if (less(a, b)) {
          rest = a;
          return {};
        }
        if (b.size() == 1) {
          Digits quotient(a.size());
          std::uint64_t remainder = 0;
          for (std::size_t i = a.size(); i-- > 0;) {
            remainder = (remainder << 32) | a[i];
            quotient[i] = static_cast<std::uint32_t>(remainder / b[0]);
            remainder %= b[0];
          }
          rest = {static_cast<std::uint32_t>(remainder)};
          return quotient;
        }

        const int shift = leading_zeros(b.back());
        const Digits divisor = shift_up(b, shift);
        const std::size_t length = b.size();
        const std::uint64_t top = divisor[length - 1];
        const std::uint64_t next = divisor[length - 2];
        rest = shift_up(a, shift);
        Digits quotient(rest.size() - length);
        for (std::size_t start = quotient.size(); start-- > 0;) {
          const std::uint64_t high = (std::uint64_t{rest[start + length]} << 32) | rest[start + length - 1];
          std::uint64_t guess = rest[start + length] < top ? high / top : 0xffffffffU;
          std::uint64_t remainder = high - guess * top;
          while (remainder <= 0xffffffffU && guess * next > ((remainder << 32) | rest[start + length - 2])) {
            --guess;
            remainder += top;
          }
          std::uint64_t carry = 0;
          std::uint64_t borrow = 0;
          for (std::size_t i = 0; i <= length; ++i) {
            carry += i < length ? guess * divisor[i] : 0;
            const std::uint64_t digit = std::uint64_t{rest[start + i]} - static_cast<std::uint32_t>(carry) - borrow;
            rest[start + i] = static_cast<std::uint32_t>(digit);
            borrow = digit >> 63;
            carry >>= 32;
          }
          if (borrow != 0) {
            --guess;
            carry = 0;
            for (std::size_t i = 0; i <= length; ++i) {
              carry += std::uint64_t{rest[start + i]} + (i < length ? divisor[i] : 0);
              rest[start + i] = static_cast<std::uint32_t>(carry);
              carry >>= 32;
            }
          }
          quotient[start] = static_cast<std::uint32_t>(guess);
        }
        rest = drop_bits(rest, static_cast<std::size_t>(shift));
        return quotient;
      }

      // A digit of the two's complement, whose carry starts at one.
      static std::uint32_t twos(bool is_negative, std::uint32_t digit, std::uint64_t& carry) {
        if (!is_negative)
          return digit;
        carry += static_cast<std::uint32_t>(~digit);
        const auto low = static_cast<std::uint32_t>(carry);
        carry >>= 32;
        return low;
      }

      template <typename Op>
      PlyBigInt bitwise(const PlyBigInt& other, Op op) const {
        const Digits& a = this->magnitude;
        const Digits& b = other.magnitude;
        const bool is_negative = op(this->negative ? 1U : 0U, other.negative ? 1U : 0U) != 0;
        Digits digits((a.size() < b.size() ? b.size() : a.size()) + 1);
        std::uint64_t carry_a = 1;
        std::uint64_t carry_b = 1;
        std::uint64_t carry = 1;
        for (std::size_t i = 0; i < digits.size(); ++i) {
          const std::uint32_t digit = op(twos(this->negative, i < a.size() ? a[i] : 0, carry_a),
                                         twos(other.negative, i < b.size() ? b[i] : 0, carry_b));
          digits[i] = twos(is_negative, digit, carry);
        }
        return PlyBigInt(is_negative, std::move(digits));
      }
    };
    """;

}
