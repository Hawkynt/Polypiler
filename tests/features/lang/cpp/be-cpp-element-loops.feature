@EndToEnd @Layer.native
Feature: C++ writes a loop over the elements of an array as a range-based for
  A loop that reads every element in order names the element and no index. Where the index is needed or the
  array may be another one in the next pass, the loop keeps its counter.

  Scenario Outline: A loop over every element has no counter
    Given the element loop "static int F(byte[] data) { int s = 0; foreach (byte b in data) s = s * 3 + b; return s; }"
    When the element loop is translated to C++ for "<profile>" and compiled with g++
    Then the element loop in C++ contains "for (std::uint8_t b : data) {"
    And the element loop in C++ does not contain "ply_at"
    And the element loop gives "18" for the bytes 1, 2 and 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An element written in an earlier pass is read with its new value
    Given the element loop "static int F(byte[] data) { int s = 0; int n = 0; foreach (byte b in data) { s = s * 10 + b; ++n; if (n < data.Length) data[n] = 7; } return s; }"
    When the element loop is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the element loop in C++ contains "for (std::uint8_t b : data) {"
    And the element loop gives "177" for the bytes 1, 2 and 3

  Scenario: A loop whose array is another one in the next pass keeps its counter
    Given the element loop "static int F(byte[] data) { int s = 0; for (int i = 0; i < data.Length; ++i) { byte b = data[i]; s = s * 10 + b; data = new byte[2]; } return s; }"
    When the element loop is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the element loop in C++ does not contain " : data)"
    And the element loop gives "10" for the bytes 1, 2 and 3
