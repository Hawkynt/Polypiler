#include <stdexcept>
#include <string>

std::optional<int> safe_div(int a, int b) {
  if (b == 0) return std::nullopt;
  return a / b;
}

int use_optional(int a, int b) {
  std::optional<int> res = safe_div(a, b);
  std::optional<int> empty{};
  std::optional<int> one{5};
  auto made = std::make_optional(3);
  int deref = *made;
  int check = (empty == std::nullopt && std::nullopt != one) ? 1 : 0;
  int val = res ? res.value() : res.value_or(-1);
  auto cond = (b == 0) ? std::nullopt : std::optional<int>{a};
  auto cond2 = (b != 0) ? std::optional<int>{a} : std::nullopt;
  return val + (res.has_value() ? 100 : 0) + deref + check + cond.value_or(0) + cond2.value_or(0);
}

void may_throw(int mode) {
  if (mode == 1) throw std::out_of_range("oob");
  if (mode == 2) throw std::invalid_argument("bad arg");
  if (mode == 3) throw std::overflow_error("ovf");
  if (mode == 4) throw std::domain_error("dom");
  if (mode == 5) throw std::runtime_error("run");
  if (mode == 6) throw std::exception();
}

int catch_modes(int mode) {
  try {
    try {
      may_throw(mode);
      return 0;
    } catch (const std::out_of_range& e) {
      return e.what() == "oob" ? 10 : -1;
    } catch (const std::invalid_argument& e) {
      return 20;
    } catch (const std::overflow_error& e) {
      return 30;
    } catch (const std::domain_error& e) {
      throw;
    }
  } catch (const std::exception& e) {
    if (e.what() == "run") return 50;
    return 40;
  } catch (...) {
    return 99;
  }
}
