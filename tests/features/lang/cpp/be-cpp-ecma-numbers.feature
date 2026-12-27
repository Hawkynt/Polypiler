@EndToEnd @Layer.native
Feature: C++ backend: ECMA-262 number conversions
  C++ leaves the conversion of a double outside the range of an integer undefined, std::round takes a
  tie away from zero and std::stoi throws. ToInt32, ToUint32, Math.round and parseInt give what node gives.

  Scenario Outline: Numbers and texts convert as in node
    Given the JavaScript functions of number conversions
    When they are translated to C++ for "<profile>"
    Then the program g++ builds of them prints what node gave

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: parseInt with a radix that is no literal is refused
    Given the JavaScript source "export function f(s) { return parseInt(s, s.length); }" of a string s
    When it is translated to C++ for "cpp/cpp20"
    Then it is refused with "PLY1102"
