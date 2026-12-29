#include "xorsum.hpp"
#include <cmath>
#include <stdexcept>

namespace xorsum {

namespace {

std::int32_t ply_g_count = 2;
std::vector<std::string> ply_g_names = std::vector<std::string>{std::string("XorSum-0"), std::string("XorSum-7")};
std::vector<std::shared_ptr<Algorithm>> ply_g_algorithms{};

} // namespace

static void initialize();

void IAlgorithmInstance::feed(const std::vector<std::uint8_t>& data) {
  this->input.insert(this->input.end(), data.begin(), data.end());
}

XorSum::XorSum(const std::string& name, std::int32_t seed) : seed(seed) {
  this->name = name;
}

std::shared_ptr<IAlgorithmInstance> XorSum::create_instance([[maybe_unused]] bool is_inverse) {
  if (this->seed == 99)
    return nullptr;
  return std::make_shared<XorSumInstance>(is_inverse ? this->seed ^ 1 : this->seed);
}

XorSumInstance::XorSumInstance(std::int32_t seed) : seed(seed) {}

void XorSumInstance::set_key(std::int32_t key) {
  this->key = key & 0x7F;
}

std::optional<std::vector<std::uint8_t>> XorSumInstance::get_mask() const {
  return this->mask_;
}

void XorSumInstance::set_mask(const std::optional<std::vector<std::uint8_t>>& mask) {
  this->mask_ = mask;
}

void XorSumInstance::explode() {
  throw std::runtime_error("boom");
}

void XorSumInstance::explode_oddly() {
  throw 42;
}

std::int32_t XorSumInstance::recurse(std::int32_t depth) {
  volatile std::int32_t frame[64] = {depth};
  return this->recurse(depth + 1) + frame[depth & 63];
}

void XorSumInstance::take_numbers(std::int32_t whole, float fraction, bool flag, const std::string& text, std::uint64_t big, std::int64_t small, std::optional<std::int32_t> nothing) {
  if (fraction != 1.5f || !flag || text != "ab\xE9" || big != UINT64_MAX || small != INT64_MIN || nothing)
    throw std::runtime_error("a number has not arrived");
  this->key ^= whole;
}

void XorSumInstance::take_reals(const std::vector<double>& reals) {
  if (!std::isnan(reals.at(0)) || reals.at(1) != -INFINITY || !std::signbit(reals.at(2)) || reals.at(3) != 0.5)
    throw std::runtime_error("a real has not arrived");
}

void XorSumInstance::take_sequences(const std::vector<std::uint8_t>& data, std::array<std::uint8_t, 2> fixed, const std::vector<std::uint32_t>& words, const std::vector<std::vector<std::int32_t>>& rows, std::shared_ptr<std::vector<std::uint8_t>> shared, std::span<const std::uint8_t> seen, std::vector<bool> flags) {
  if (!flags.at(0) || flags.at(1))
    throw std::runtime_error("a truth value has not arrived");
  this->key ^= data.at(0) ^ fixed.at(1) ^ static_cast<std::int32_t>(words.at(0)) ^ rows.at(0).at(0) ^ shared->at(0) ^ seen[0];
}

void XorSumInstance::take_either(const std::variant<std::uint8_t, std::string, std::vector<std::uint8_t>>& value) {
  this->key ^= 1 << value.index();
}

void XorSumInstance::take_byte(std::uint8_t value) {
  this->key ^= value;
}

void XorSumInstance::take_small(std::int8_t value) {
  this->key ^= value & 0xFF;
}

void XorSumInstance::take_real(double value) const {
  if (value != 1)
    throw std::runtime_error("a real has not arrived");
}

void XorSumInstance::take_cipher(std::shared_ptr<XorSumInstance> cipher) {
  this->key ^= cipher->key ^ cipher->width;
}

void XorSumInstance::take_algorithm(std::shared_ptr<XorSum> algorithm) {
  this->key ^= algorithm->seed;
}

void XorSumInstance::take_box(PlyBox<std::int32_t> box) {
  this->key ^= box.held;
}

std::vector<std::uint8_t> XorSumInstance::result() {
  std::int32_t sum = this->seed ^ this->key ^ static_cast<std::int32_t>(this->turns) ^ this->width ^ this->hidden ^ (this->flag ? 1 : 0);
  if (this->mask_)
    sum ^= this->mask_->at(0);
  if (!this->view.empty())
    sum ^= this->view[0];
  for (const std::uint8_t item : this->input)
    sum = (sum ^ item) & 0xFF;
  return std::vector<std::uint8_t>{static_cast<std::uint8_t>(sum)};
}

static void initialize() {
  ply_g_algorithms.push_back(nullptr);
  ply_g_algorithms.push_back(std::make_shared<XorSum>(ply_g_names[0], 0));
  ply_g_algorithms.push_back(std::make_shared<XorSum>(ply_g_names[static_cast<std::size_t>(ply_g_count - 1)], 7));
  ply_g_algorithms.push_back(std::make_shared<XorSum>("XorSum-99", 99));
}

namespace {
struct PlyModuleInit { PlyModuleInit() { initialize(); } };
PlyModuleInit ply_module_init_{};
} // namespace

} // namespace xorsum
