#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <vector>

;
namespace ns {
  ;
  constexpr int kNegInt = -7;
  constexpr double kNegDbl = -2.5;
  constexpr double kIntAsDbl = 3;
  constexpr char kChar = 'Z';
  static int gDefaultInt;
  static int gDefaultArr[3];
  static std::string gDefaultStr;
}

enum ExprEnum {
  E0 = 'A',
  E1 = +1 + 2 - 1,
  E2 = -(-2) * 3,
  E3 = (1 << 2) | 1
};

enum ExprEnum2 {
  F0 = ~0,
  F1 = E1 + 1
};

constexpr ExprEnum kEnumConst = E1;
const int kDynArr[2] = { 1, 2 + 3 };
const std::string kDynStrs[1] = { ns::gDefaultStr };

struct HasDefaults {
  public:
  ;
  int a;
  double b;
  bool c;
  std::array<int, 2> arr;
};

struct Simple {
  int v;
};

struct Nested {
  Simple s;
  bool b;
  double d;
};

int take_span(std::span<const int> sp) {
  int s = 0;
  for (int x : sp.subspan(0)) s += x;
  return s;
}

template<typename T>
T unwrap_opt(std::optional<T> o) {
  return o.value_or(0);
}

template<typename T>
T read_ptr(const T* p) {
  return p[0];
}

int edge_conversions(bool flag, int x, uint32_t u, float f, std::string str, const std::vector<int>& vecParam) {
  int fromBool = flag;
  double dblFromBool = flag;
  bool fromInt = x;
  bool fromStr = str;
  bool bEq = (flag == fromInt) && (flag != fromStr);
  int a = +flag;
  int i32PlusU32 = static_cast<int>(x + u);
  float fPlusI = f + x;
  std::vector<int> emptyVec{};
  std::vector<int> fromParam = vecParam;
  int listSum = 0;
  for (auto item : fromParam) listSum += item;
  for (int item : emptyVec) listSum += item;
  int fromVecSpan = take_span(fromParam);

  Simple sDef;
  std::optional<int> oDef;
  int scalarBrace{};
  int scalarBrace1{4};
  Nested nested{Simple{1}};
  int uninit;
  uninit = 5;

  std::optional<double> optD = 3;
  int optVal = unwrap_opt(std::optional<int>{9});
  int ptrVal = read_ptr(vecParam.data());

  ExprEnum ee = static_cast<ExprEnum>(1);
  int eeBack = static_cast<int>(ee);
  int eeProm = +ee;
  int arrIdx = vecParam[ee];

  int acc = 0;
  for (acc = 0; acc < 2; acc += 1) { }

  double fCasted = static_cast<double>(kEnumConst);
  int gRead = ns::kNegInt + static_cast<int>(ns::kNegDbl) + static_cast<int>(ns::kIntAsDbl)
    + static_cast<int>(ns::kChar) + ns::gDefaultInt + ns::gDefaultArr[0] + static_cast<int>(ns::gDefaultStr.size())
    + kDynArr[1] + static_cast<int>(kDynStrs[0].size());

  std::span<const uint32_t> u32sp = std::array<uint32_t, 2>{1u, 2u};
  auto reint = reinterpret_cast<std::span<const uint8_t>>(u32sp);

  return fromBool + (int)dblFromBool + (bEq ? 1 : 0) + a + i32PlusU32 + (int)fPlusI
    + listSum + fromVecSpan + sDef.v + oDef.value_or(1) + scalarBrace + scalarBrace1
    + nested.s.v + uninit + (int)optD.value() + optVal + ptrVal + eeBack + eeProm
    + arrIdx + acc + (int)fCasted + gRead + (int)reint.size() + static_cast<int>(E0) + static_cast<int>(F0) + static_cast<int>(F1);
}
