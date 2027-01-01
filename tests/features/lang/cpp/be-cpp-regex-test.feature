@EndToEnd @Layer.native
Feature: C++ backend: tests of regular expressions
  std::regex compiles its pattern when the program runs, by the rules of a locale. The test of a
  literal is a loop over the text instead: over one class, or over the states of a constant program.

  Scenario Outline: Texts match as in node
    Given the JavaScript functions that test regular expressions
    When they are translated to C++ for "<profile>"
    Then the program g++ builds of them prints what node gave

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A pattern of too many states is refused
    Given the JavaScript source "export function f(s) { return /^(?:ab){3000}$/.test(s); }" of a string s
    When it is translated to C++ for "cpp/cpp20"
    Then it is refused with "PLY1452"
