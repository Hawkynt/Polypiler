@EndToEnd @Layer.native
Feature: C++ appends a range of an array to a list in one call
  A loop that only appends consecutive elements is one insert. A part that ends outside its source appends what
  is there and throws, and a loop that does more than append stays a loop.

  Scenario Outline: All elements of an array are one insert
    Given the appending class with "static List<int> F(int[] data, int from, int to) { var list = new List<int>(); list.Add(9); for (int i = 0; i < data.Length; ++i) list.Add(data[i]); return list; }"
    When the appending class is translated to C++ for "<profile>" and compiled with g++
    Then the appending C++ contains "list.insert(list.end(), data.begin(), data.end());"
    And the appending program prints "9 1 2 3" for 0 and 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: A part of an array is one call, and throws where it ends outside
    Given the appending class with "static List<int> F(int[] data, int from, int to) { var list = new List<int>(); try { for (int i = from; i < to; ++i) list.Add(data[i]); } catch (IndexOutOfRangeException) { list.Add(8); } return list; }"
    When the appending class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the appending C++ contains "ply_append(list, data, from, to);"
    And the appending program prints "<text>" for <from> and <to>

    Examples:
      | from | to | text  |
      | 0    | 3  | 1 2 3 |
      | 1    | 2  | 2     |
      | 2    | 2  |       |
      | 1    | 4  | 2 3 8 |
      | -1   | 2  | 8     |

  Scenario: A loop that does more than append stays a loop
    Given the appending class with "static List<int> F(int[] data, int from, int to) { var list = new List<int>(); for (int i = 0; i < data.Length; ++i) list.Add(data[i] + 1); return list; }"
    When the appending class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the appending C++ does not contain "insert("
    And the appending program prints "2 3 4" for 0 and 0
