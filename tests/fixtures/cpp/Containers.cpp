#include <cstdint>
#include <cstring>
#include <algorithm>
#include <span>
#include <string>
#include <vector>

int span_and_pointer_ops(std::span<const int> ro, std::span<int> rw, const int* p, int* out_p) {
  int s = 0;
  if (!ro.empty()) {
    s += ro.front() + ro.back();
    auto sub = ro.subspan(1);
    auto sub2 = ro.subspan(0, 2);
    auto fst = ro.first(1);
    auto lst = ro.last(1);
    s += (int)sub.size() + (int)sub2.size() + fst[0] + lst[0];
  }
  for (auto x : ro) s += x;
  rw[0] = *p + 1;
  out_p[0] = rw[0];
  return s + (int)rw.size();
}

std::vector<int> vector_ops(const std::vector<int>& input) {
  std::vector<int> v;
  std::vector<int> init = {10, 20};
  for (auto x : input) v.push_back(x * 2);
  v.push_back(99);
  v.pop_back();
  v[0] += init.front() + init.back() + (init.empty() ? 1 : 0);
  int check = v.at(0) + v.back() + (int)v.size();
  init.clear();
  v.push_back(check);
  return v;
}

int array_and_memory_ops() {
  std::array<int, 4> a = {1, 2};
  std::array<int, 4> b;
  b.fill(5);
  std::copy(a.begin(), a.end(), b.begin());
  std::fill(a.begin(), a.end(), 7);
  int raw[4] = {10, 20, 30, 40};
  int dst[4];
  std::memcpy(dst, raw, 4 * sizeof(int));
  std::array<uint8_t, 4> b1 = {1, 2, 3, 4};
  std::array<uint8_t, 4> b2;
  std::memcpy(b2.data(), b1.data(), 4);
  std::span<uint8_t> sp1 = b1;
  std::span<uint8_t> sp2 = b2;
  std::ranges::fill(sp1, 9);
  std::ranges::copy(sp1, sp2);
  std::memcpy(sp2.data(), sp1.data(), 2);
  return a.front() + a.back() + b.at(0) + b.at(1) + (int)a.size() + (a.empty() ? 1 : 0)
    + dst[0] + dst[3] + (int)b2[0] + (int)b2[3];
}

int string_ops(const std::string& a, std::string b) {
  std::string combined = a + " " "world";
  combined += b;
  int score = (int)combined.size() + (int)combined.length();
  if (!combined.empty()) score += (int)combined[0] + (int)combined.at(1);
  if (combined.starts_with("hi")) score += 100;
  if (combined.ends_with("!")) score += 200;
  if (combined.contains("world")) score += 300;
  if (combined.find("world") != std::string::npos) score += 400;
  if (combined.find("world", 2) != std::string::npos) score += 500;
  if (combined.substr(0, 2) == "hi" && combined.substr(3) != "x") score += 600;
  if (a < b && a <= b && b > a && b >= a && a.compare(b) < 0) score += 700;
  std::string empty_s;
  if (empty_s.empty() && a != nullptr) score += 800;
  return score;
}
