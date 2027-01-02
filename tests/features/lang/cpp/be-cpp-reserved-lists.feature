@EndToEnd @Layer.native
Feature: C++ reserves the elements a counted loop appends to a new list
  A new list that a counted loop fills is given its capacity in front of the loop, where the number of elements
  is the length of something that exists or a small constant, or where every pass is certain to append. What a loop
  between constants in a pass appends counts as often as it runs. Any other loop stays as it is.

  Scenario Outline: The length of an array is reserved
    Given the reserving class with "static List<int> F(int[] data, int n) { var list = new List<int>(); for (int i = 0; i < data.Length; ++i) list.Add(data[i] + n); return list; }"
    When the reserving class is translated to C++ for "<profile>" and compiled with g++
    Then the reserving C++ contains "list.reserve(data.size());"
    And the reserving program prints "3 4 5" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A step of two reserves half of it, rounded up
    Given the reserving class with "static List<int> F(int[] data, int n) { var list = new List<int>(); for (int i = 0; i < data.Length; i += 2) list.Add(data[i] * n); return list; }"
    When the reserving class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the reserving C++ contains "list.reserve((data.size() + 1) / 2);"
    And the reserving program prints "2 6" for 2

  Scenario Outline: A number the caller gives is reserved where every pass appends
    Given the reserving class with "static List<int> F(int[] data, int n) { var list = new List<int>(); for (int i = 0; i < n; ++i) list.Add(i ^ 5); return list; }"
    When the reserving class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the reserving C++ contains "list.reserve(static_cast<std::size_t>(std::max<std::int32_t>(n, 0)));"
    And the reserving program prints "<printed>" for <n>

    Examples:
      | n           | printed |
      | 3           | 5 4 7   |
      | 0           |         |
      | -2147483648 |         |

  Scenario: A number the caller gives is not reserved where a pass can throw
    Given the reserving class with "static List<int> F(int[] data, int n) { var list = new List<int>(); try { for (int i = 0; i < n; ++i) list.Add(data[i] + 1); } catch (IndexOutOfRangeException) { list.Add(9); } return list; }"
    When the reserving class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the reserving C++ does not contain "reserve("
    And the reserving program prints "2 3 4 9" for 2147483647

  Scenario Outline: The appends of a loop within the loop are reserved
    Given the reserving class with "static List<int> F(int[] data, int n) { var list = new List<int>(); for (int i = 0; i < data.Length; ++i) for (int j = 1; j >= 0; --j) list.Add(data[i] * n + j); return list; }"
    When the reserving class is translated to C++ for "<profile>" and compiled with g++
    Then the reserving C++ contains "list.reserve(data.size() * 2);"
    And the reserving program prints "3 2 5 4 7 6" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The appends of an inner loop to a number the caller gives are not reserved
    Given the reserving class with "static List<int> F(int[] data, int n) { var list = new List<int>(); for (int i = 0; i < data.Length; ++i) for (int j = 0; j < n; ++j) list.Add(data[i] + j); return list; }"
    When the reserving class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the reserving C++ does not contain "reserve("
    And the reserving program prints "1 2 2 3 3 4" for 2
