@EndToEnd @Layer.native
Feature: C++ reads the part of a text it only parses where it is
  parseInt(hex.substr(i, 2), 16) reads two characters of a text that stays as it is: a std::string_view of
  them, whose substr clamps the length as substr of ECMA-262 does (#4675, #4676).

  Scenario Outline: A part of a text that is only parsed is read where it is
    Given the storing module "function part(s, n) { return parseInt(s.substr(1, n), 10) | 0; } export function f(n) { return part('12345', n | 0); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "ply_parse_int_ecma(ply_str_view(s, "
    And the storing C++ has 0 "ply_str_sub"
    And "f" of the storing C++ gives 234 for 3 and 2345 for 9

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A part of a text that is kept is a text of its own
    Given the storing module "function twice(s, n) { const p = s.substr(1, n); return p + p; } export function f(n) { return parseInt(twice('12345', n | 0), 10) | 0; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "p = ply_str_sub(s, "
    And the storing C++ has 0 "ply_str_view"
    And "f" of the storing C++ gives 22 for 1 and 2323 for 2

  Scenario Outline: A loop over pairs of digits takes them with substr
    Given the storing module "function sum(s) { let t = 0; for (let i = 0; i < s.length; i += 2) t += parseInt(s.substr(i, 2), 16); return t; } export function f(n) { return sum(n > 0 ? '00ff7f' : 'abc'); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "ply_parse_int_ecma(std::string_view(s).substr(static_cast<std::size_t>(i), 2), 16)"
    And "f" of the storing C++ gives 183 for 0 and 382 for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An index that is moved ahead of the part keeps its clamp
    Given the storing module "function sum(s) { let t = 0; for (let i = 0; i < s.length; i += 2) { i += 1; t += parseInt(s.substr(i, 2), 16) | 0; } return t; } export function f(n) { return sum(n > 0 ? '00ff7f' : 'abc'); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 0 "substr(static_cast<std::size_t>(i), 2)"
    And "f" of the storing C++ gives 188 for 0 and 142 for 1
