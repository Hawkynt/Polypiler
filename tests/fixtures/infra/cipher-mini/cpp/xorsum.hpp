// A stand-in translation of algorithms/checksum/xorsum.js to C++, of the form the harness of
// polypiler-tooling cipher kat reaches a translation through: classes in a namespace, objects behind
// std::shared_ptr, members in snake_case and the registered algorithms in a variable of an unnamed
// namespace. The methods take_* check that the driver gives each recorded value as the declared type.
// Written for the tests of #3203.
#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <variant>
#include <vector>

namespace xorsum {

class Algorithm;
class IAlgorithmInstance;
class XorSum;
class XorSumInstance;

template <typename T>
class PlyBox {
public:
  T held{};
};

class IAlgorithmInstance : public std::enable_shared_from_this<IAlgorithmInstance> {
public:
  std::vector<std::uint8_t> input{};

  virtual ~IAlgorithmInstance() = default;
  virtual void feed(const std::vector<std::uint8_t>& data);
  virtual std::vector<std::uint8_t> result() = 0;
};

class Algorithm : public std::enable_shared_from_this<Algorithm> {
public:
  std::string name{};

  virtual ~Algorithm() = default;
  virtual std::shared_ptr<IAlgorithmInstance> create_instance(bool is_inverse) = 0;
};

class XorSum : public Algorithm {
public:
  std::int32_t seed{};

  virtual ~XorSum() = default;
  XorSum(const std::string& name, std::int32_t seed);
  std::shared_ptr<IAlgorithmInstance> create_instance(bool is_inverse) override;
};

class XorSumInstance : public IAlgorithmInstance {
public:
  std::int32_t seed{};
  std::int32_t key{};
  double turns{};
  std::uint8_t width{};
  bool flag{};
  std::span<const std::uint8_t> view{};
  PlyBox<std::int32_t> box{};

  virtual ~XorSumInstance() = default;
  explicit XorSumInstance(std::int32_t seed);
  void set_key(std::int32_t key);
  std::optional<std::vector<std::uint8_t>> get_mask() const;
  void set_mask(const std::optional<std::vector<std::uint8_t>>& mask);
  void explode();
  void explode_oddly();
  std::int32_t recurse(std::int32_t depth);
  void take_numbers(std::int32_t whole, float fraction, bool flag, const std::string& text, std::uint64_t big, std::int64_t small, std::optional<std::int32_t> nothing);
  void take_reals(const std::vector<double>& reals);
  void take_sequences(const std::vector<std::uint8_t>& data, std::array<std::uint8_t, 2> fixed, const std::vector<std::uint32_t>& words, const std::vector<std::vector<std::int32_t>>& rows, std::shared_ptr<std::vector<std::uint8_t>> shared, std::span<const std::uint8_t> seen, std::vector<bool> flags);
  void take_either(const std::variant<std::uint8_t, std::string, std::vector<std::uint8_t>>& value);
  void take_byte(std::uint8_t value);
  void take_small(std::int8_t value);
  void take_real(double value) const;
  void take_cipher(std::shared_ptr<XorSumInstance> cipher);
  void take_algorithm(std::shared_ptr<XorSum> algorithm);
  void take_box(PlyBox<std::int32_t> box);
  std::vector<std::uint8_t> result() override;

private:
  std::int32_t hidden{};
  std::optional<std::vector<std::uint8_t>> mask_{};
};

} // namespace xorsum
