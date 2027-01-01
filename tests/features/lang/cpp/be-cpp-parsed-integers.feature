@EndToEnd @Layer.native
Feature: C++ parses a number for an integer as one
  parseInt(hex.substr(i, 2), 16) that is stored in a byte was a double in between. One to eight digits
  are read as an integer, every other text as before (#4744).

  Scenario Outline: A number parsed for an integer is parsed as one
    Given the storing module "function word(s) { return parseInt(s, 16) | 0; } export function f(n) { return word(n > 0 ? 'ffffffff' : '7f'); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "return ply_parse_int32(s, 16);"
    And the storing C++ has 0 "ply_to_int32(ply_parse_int_ecma(s"
    And "f" of the storing C++ gives 127 for 0 and -1 for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A text that is not digits alone keeps the value of parseInt
    Given the storing module "function word(s) { return parseInt(s, 16) | 0; } export function f(n) { return word(n > 0 ? ' -0x1fz' : 'z'); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "return ply_parse_int32(s, 16);"
    And "f" of the storing C++ gives 0 for 0 and -31 for 1

  Scenario: A number that stays a number is a double
    Given the storing module "function half(s) { return parseInt(s, 10) / 2; } export function f(n) { return half(n > 0 ? '5' : '8') * 2; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "ply_parse_int_ecma(s, 10)"
    And the storing C++ has 0 "ply_parse_int32"
    And "f" of the storing C++ gives 8 for 0 and 5 for 1
