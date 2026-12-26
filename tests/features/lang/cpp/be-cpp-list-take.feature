@EndToEnd @Layer.native
Feature: C++ takes a range of elements from a list in one call
  A loop that moves consecutive elements of one list to another removes them at once. A range that ends outside
  its list moves what is there and throws, and a loop that does more stays a loop.

  Scenario Outline: A range is taken at once
    Given the taking class with "static List<int> F(List<int> data, int from, int k) { var taken = new List<int>(); try { int left = k; while (left > 0) { taken.Add(data[from]); data.RemoveAt(from); left--; } } catch (ArgumentOutOfRangeException) { taken.Add(9); } taken.AddRange(data); return taken; }"
    When the taking class is translated to C++ for "<profile>" and compiled with g++
    Then the taking C++ contains "ply_list_take("
    And the taking program prints "<text>" for <from> and <k>

    Examples:
      | profile   | from | k  | text      |
      | cpp/cpp17 | 0    | 2  | 1 2 3 4   |
      | cpp/cpp20 | 1    | 2  | 2 3 1 4   |
      | cpp/cpp23 | 2    | 2  | 3 4 1 2   |
      | cpp/cpp20 | 4    | 0  | 1 2 3 4   |
      | cpp/cpp20 | 1    | -1 | 1 2 3 4   |
      | cpp/cpp20 | 2    | 3  | 3 4 9 1 2 |
      | cpp/cpp20 | -1   | 1  | 9 1 2 3 4 |

  Scenario: A loop that changes the elements stays a loop
    Given the taking class with "static List<int> F(List<int> data, int from, int k) { var taken = new List<int>(); int left = k; while (left > 0) { taken.Add(data[from] + 1); data.RemoveAt(from); left--; } taken.AddRange(data); return taken; }"
    When the taking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the taking C++ does not contain "ply_list_take("
    And the taking program prints "2 3 3 4" for 0 and 2
