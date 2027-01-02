@EndToEnd @Layer.native
Feature: C++ has no parentheses around an expression that stands alone
  A condition, a value, an argument and the object of a member are delimited by their place. Parentheses stay
  between operators, and where the meaning or a warning of the compiler needs them.

  Scenario Outline: A condition and a result have one pair or none
    Given the plain function "static int F(byte[] data) { if (data.Length > 2) return data[0] + data[1]; return 0; }"
    When the plain function is translated to C++ for "<profile>" and compiled with g++
    Then the plain function in C++ contains "if (static_cast<std::int32_t>(data.size()) > 2) {"
    And the plain function in C++ does not contain "(("
    And the plain function gives "3" for the bytes 1, 2 and 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The operand of a negation keeps the pair it needs
    Given the plain function "static int F(byte[] data) { bool small = data[0] < 5; if (!(small && data[1] > 7)) return 4; return 5; }"
    When the plain function is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the plain function in C++ contains "if (!(small && "
    And the plain function gives "4" for the bytes 1, 2 and 3

  Scenario: Parentheses between operators stay
    Given the plain function "static int F(byte[] data) { return (data[0] + data[1]) * data[2]; }"
    When the plain function is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the plain function gives "9" for the bytes 1, 2 and 3

  Scenario Outline: The negation of a comparison is the opposite one
    Given the plain function "static int F(byte[] data) { int a = data[0], b = data[1]; if (!(a >= b)) return !(a == 1) ? 4 : 5; return 6; }"
    When the plain function is translated to C++ for "<profile>" and compiled with g++
    Then the plain function in C++ contains "if (a < b) {"
    And the plain function in C++ contains "a != 1"
    And the plain function in C++ does not contain "!("
    And the plain function gives "5" for the bytes 1, 2 and 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The negation of a comparison of floats stays, as NaN is neither below nor above
    Given the plain function "static int F(byte[] data) { double d = data[0] > 0 ? double.NaN : 1.0; if (!(d < data[1])) return 4; return 5; }"
    When the plain function is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the plain function in C++ contains "if (!(d < "
    And the plain function gives "4" for the bytes 1, 2 and 3
