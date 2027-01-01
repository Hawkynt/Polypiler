// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.Cpp;

internal static partial class CppHelpers {

  /// <summary>The arbitrary-precision integer of the IR (<c>IrBigInts</c>), a type C++ has none for (#3239).</summary>
  public const string PlyBigInt = "PlyBigInt";

  /// <summary>
  /// The type of <see cref="PlyBigInt"/>: a value, so that a copy never shares its digits, with the operators
  /// of C++'s own integers. It allocates only for more digits than it holds itself (#3255), and computes two values
  /// of up to 64 bits as words. The algorithms are converted from num-bigint 0.5.1 (MIT,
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
      // Up to nine digits stand in the value itself, 256 bits and a carry; more in a vector, which is empty until then.
      class Digits {
      public:
        Digits() = default;

        explicit Digits(std::size_t size)
          : count(size <= in_place ? static_cast<std::uint32_t>(size) : 0), many(size <= in_place ? 0 : size) {}

        Digits(std::initializer_list<std::uint32_t> digits) : Digits(digits.size()) {
          std::copy(digits.begin(), digits.end(), this->data());
        }

        // The digits of a number of 64 bits, and of a carry out of them.
        explicit Digits(std::uint64_t word, bool carry)
          : few{static_cast<std::uint32_t>(word), static_cast<std::uint32_t>(word >> 32), carry ? 1U : 0U},
            count(carry ? 3U : (word != 0 ? 1U : 0U) + (word >> 32 != 0 ? 1U : 0U)) {}

        std::size_t size() const { return this->many.empty() ? this->count : this->many.size(); }

        bool empty() const { return this->size() == 0; }

        std::uint32_t* data() { return this->many.empty() ? this->few : this->many.data(); }

        const std::uint32_t* data() const { return this->many.empty() ? this->few : this->many.data(); }

        std::uint32_t operator[](std::size_t index) const { return this->data()[index]; }

        std::uint32_t back() const { return this->data()[this->size() - 1]; }

        bool is_word() const { return this->many.empty() && this->count <= 2; }

        // The value modulo 2^64: the digits above the last one in place are zero.
        std::uint64_t word() const {
          const std::uint32_t* digits = this->data();
          return digits[0] | std::uint64_t{digits[1]} << 32;
        }

        // Drops the zeros at the top, and the vector where the rest fits in place.
        void trim() {
          const std::uint32_t* digits = this->data();
          std::size_t length = this->size();
          while (length > 0 && digits[length - 1] == 0)
            --length;
          if (this->many.empty()) {
            this->count = static_cast<std::uint32_t>(length);
          } else if (length > in_place) {
            this->many.resize(length);
          } else {
            std::copy_n(digits, length, this->few);
            this->count = static_cast<std::uint32_t>(length);
            this->many = {};
          }
        }

        bool operator==(const Digits& other) const {
          return this->size() == other.size() && std::equal(this->data(), this->data() + this->size(), other.data());
        }

      private:
        static constexpr std::size_t in_place = 9;

        std::uint32_t few[in_place] = {};
        std::uint32_t count = 0;
        std::vector<std::uint32_t> many{};
      };

      bool negative = false;
      Digits magnitude{};

      PlyBigInt() = default;

      PlyBigInt(bool is_negative, std::uint64_t word, bool carry)
        : negative(is_negative && (carry || word != 0)), magnitude(word, carry) {}

      PlyBigInt(bool is_negative, Digits digits) : negative(is_negative), magnitude(std::move(digits)) {
        this->magnitude.trim();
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
        this->magnitude = Digits(rest, false);
      }

      // The number truncated towards zero, exactly.
      static PlyBigInt of_double(double number) {
        if (!std::isfinite(number))
          throw std::overflow_error("integer overflow");
        if (std::fabs(number) < 9223372036854775808.0)
          return PlyBigInt(static_cast<std::int64_t>(number));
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
        const std::uint32_t* right = b.data();
        const std::size_t length = b.size();
        for (std::size_t i = 0; i < a.size(); ++i) {
          std::uint32_t* digits = product.data() + i;
          const std::uint64_t factor = a[i];
          std::uint64_t carry = 0;
          for (std::size_t j = 0; j < length; ++j) {
            carry += digits[j] + factor * right[j];
            digits[j] = static_cast<std::uint32_t>(carry);
            carry >>= 32;
          }
          digits[length] = static_cast<std::uint32_t>(carry);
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
        return this->bitwise(other, [](std::uint64_t a, std::uint64_t b) { return a & b; });
      }

      PlyBigInt operator|(const PlyBigInt& other) const {
        return this->bitwise(other, [](std::uint64_t a, std::uint64_t b) { return a | b; });
      }

      PlyBigInt operator^(const PlyBigInt& other) const {
        return this->bitwise(other, [](std::uint64_t a, std::uint64_t b) { return a ^ b; });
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
        const std::uint64_t value = this->magnitude.word();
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
        const std::uint32_t* left = a.data();
        const std::uint32_t* right = b.data();
        for (std::size_t i = a.size(); i-- > 0;)
          if (left[i] != right[i])
            return left[i] < right[i];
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
        const std::uint32_t* left = longer.data();
        const std::uint32_t* right = shorter.data();
        const std::size_t length = longer.size();
        const std::size_t common = shorter.size();
        Digits sum(length + 1);
        std::uint32_t* digits = sum.data();
        std::uint64_t carry = 0;
        for (std::size_t i = 0; i < length; ++i) {
          carry += std::uint64_t{left[i]} + (i < common ? right[i] : 0);
          digits[i] = static_cast<std::uint32_t>(carry);
          carry >>= 32;
        }
        digits[length] = static_cast<std::uint32_t>(carry);
        return sum;
      }

      // The difference where a is not below b.
      static Digits subtract(const Digits& a, const Digits& b) {
        Digits difference(a.size());
        const std::uint32_t* left = a.data();
        const std::uint32_t* right = b.data();
        std::uint32_t* digits = difference.data();
        const std::size_t length = a.size();
        const std::size_t common = b.size();
        std::uint64_t borrow = 0;
        for (std::size_t i = 0; i < length; ++i) {
          const std::uint64_t digit = std::uint64_t{left[i]} - (i < common ? right[i] : 0) - borrow;
          digits[i] = static_cast<std::uint32_t>(digit);
          borrow = digit >> 63;
        }
        return difference;
      }

      PlyBigInt plus(const PlyBigInt& other, bool other_negative) const {
        const Digits& a = this->magnitude;
        const Digits& b = other.magnitude;
        if (a.is_word() && b.is_word()) {
          const std::uint64_t left = a.word();
          const std::uint64_t right = b.word();
          if (this->negative == other_negative)
            return PlyBigInt(this->negative, left + right, left + right < left);
          return left < right ? PlyBigInt(other_negative, right - left, false) : PlyBigInt(this->negative, left - right, false);
        }
        if (this->negative == other_negative)
          return PlyBigInt(this->negative, add(this->magnitude, other.magnitude));
        return less(this->magnitude, other.magnitude)
          ? PlyBigInt(other_negative, subtract(other.magnitude, this->magnitude))
          : PlyBigInt(this->negative, subtract(this->magnitude, other.magnitude));
      }

      // The digits times 2^count, with one digit above them.
      static Digits shift_up(const Digits& digits, std::size_t count) {
        const std::size_t whole = count / 32;
        const std::size_t length = digits.size();
        const std::uint32_t* from = digits.data();
        Digits shifted(length + whole + 1);
        std::uint32_t* to = shifted.data() + whole;
        std::uint64_t carry = 0;
        for (std::size_t i = 0; i < length; ++i) {
          carry |= std::uint64_t{from[i]} << (count % 32);
          to[i] = static_cast<std::uint32_t>(carry);
          carry >>= 32;
        }
        to[length] = static_cast<std::uint32_t>(carry);
        return shifted;
      }

      static Digits drop_bits(const Digits& digits, std::size_t count) {
        const std::size_t whole = count / 32;
        if (whole >= digits.size())
          return {};
        Digits shifted(digits.size() - whole);
        const std::uint32_t* from = digits.data() + whole;
        std::uint32_t* to = shifted.data();
        std::uint64_t higher = 0;
        for (std::size_t i = shifted.size(); i-- > 0;) {
          higher = (higher << 32) | from[i];
          to[i] = static_cast<std::uint32_t>(higher >> (count % 32));
        }
        return shifted;
      }

      PlyBigInt shifted(std::int64_t count) const {
        if (count >= 0) {
          if (this->magnitude.empty())
            return *this;
          return PlyBigInt(this->negative, shift_up(this->magnitude, static_cast<std::size_t>(count)));
        }
        const auto dropped = static_cast<std::size_t>(-count);
        if (!this->negative && this->magnitude.is_word())
          return PlyBigInt(false, dropped < 64 ? this->magnitude.word() >> dropped : 0, false);
        if (!this->negative)
          return PlyBigInt(false, drop_bits(this->magnitude, dropped));
        // Rounded down: the quotient of the magnitude less one, and one.
        Digits quotient = drop_bits(subtract(this->magnitude, {1}), dropped);
        quotient.trim();
        return PlyBigInt(true, add(quotient, {1}));
      }

      // Knuth's algorithm D: the quotient of two magnitudes, and the rest.
      static Digits divide(const Digits& a, const Digits& b, Digits& rest) {
        if (b.empty())
          throw std::domain_error("divide by zero");
        if (less(a, b)) {
          rest = a;
          return {};
        }
        if (a.is_word()) {
          rest = Digits(a.word() % b.word(), false);
          return Digits(a.word() / b.word(), false);
        }
        if (b.size() == 1) {
          Digits quotient(a.size());
          const std::uint32_t* from = a.data();
          std::uint32_t* to = quotient.data();
          const std::uint64_t digit = b[0];
          std::uint64_t remainder = 0;
          for (std::size_t i = a.size(); i-- > 0;) {
            remainder = (remainder << 32) | from[i];
            to[i] = static_cast<std::uint32_t>(remainder / digit);
            remainder %= digit;
          }
          rest = Digits(remainder, false);
          return quotient;
        }

        const auto shift = static_cast<std::size_t>(leading_zeros(b.back()));
        const Digits normalized = shift_up(b, shift);
        const std::uint32_t* divisor = normalized.data();
        const std::size_t length = b.size();
        const std::uint64_t top = divisor[length - 1];
        const std::uint64_t next = divisor[length - 2];
        rest = shift_up(a, shift);
        Digits quotient(rest.size() - length);
        std::uint32_t* to = quotient.data();
        for (std::size_t start = quotient.size(); start-- > 0;) {
          std::uint32_t* part = rest.data() + start;
          const std::uint64_t high = (std::uint64_t{part[length]} << 32) | part[length - 1];
          std::uint64_t guess = part[length] < top ? high / top : 0xffffffffU;
          std::uint64_t remainder = high - guess * top;
          while (remainder <= 0xffffffffU && guess * next > ((remainder << 32) | part[length - 2])) {
            --guess;
            remainder += top;
          }
          std::uint64_t carry = 0;
          std::uint64_t borrow = 0;
          for (std::size_t i = 0; i <= length; ++i) {
            carry += i < length ? guess * divisor[i] : 0;
            const std::uint64_t digit = std::uint64_t{part[i]} - static_cast<std::uint32_t>(carry) - borrow;
            part[i] = static_cast<std::uint32_t>(digit);
            borrow = digit >> 63;
            carry >>= 32;
          }
          if (borrow != 0) {
            --guess;
            carry = 0;
            for (std::size_t i = 0; i <= length; ++i) {
              carry += std::uint64_t{part[i]} + (i < length ? divisor[i] : 0);
              part[i] = static_cast<std::uint32_t>(carry);
              carry >>= 32;
            }
          }
          to[start] = static_cast<std::uint32_t>(guess);
        }
        rest = drop_bits(rest, shift);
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
        if (!this->negative && !other.negative && a.is_word() && b.is_word())
          return PlyBigInt(false, op(a.word(), b.word()), false);
        const bool is_negative = op(std::uint64_t{this->negative}, std::uint64_t{other.negative}) != 0;
        Digits result((a.size() < b.size() ? b.size() : a.size()) + 1);
        std::uint32_t* digits = result.data();
        std::uint64_t carry_a = 1;
        std::uint64_t carry_b = 1;
        std::uint64_t carry = 1;
        for (std::size_t i = 0; i < result.size(); ++i) {
          const std::uint64_t digit = op(std::uint64_t{twos(this->negative, i < a.size() ? a[i] : 0, carry_a)},
                                         std::uint64_t{twos(other.negative, i < b.size() ? b[i] : 0, carry_b)});
          digits[i] = twos(is_negative, static_cast<std::uint32_t>(digit), carry);
        }
        return PlyBigInt(is_negative, std::move(result));
      }
    };
    """;

}
