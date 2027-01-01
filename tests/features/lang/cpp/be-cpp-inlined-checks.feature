@EndToEnd @Layer.native
Feature: C++ checks an index and a reference without a call
  g++ inlines the check of an element and of a reference; what it throws stays what it was.

  Scenario Outline: An index outside the array is still an exception
    Given the checking class with "public static int F(int n) { var data = new int[] { 3, 1, 4 }; return data[n]; }"
    When the checking class is translated to C++ for "<profile>" and compiled with g++
    Then the object code calls no "ply_at"
    And the checking program prints "4" for 2
    And the checking program prints "index out of range" for 3
    And the checking program prints "index out of range" for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A null reference is still an exception
    Given the checking class with "class Cell { public int V; public Cell(int v) { V = v; } } static int Read(Cell c) => c.V; public static int F(int n) => Read(n < 0 ? null : new Cell(n));"
    When the checking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the object code calls no "ply_nonnull"
    And the checking program prints "5" for 5
    And the checking program prints "null reference" for -1

  Scenario: A length is tested with empty
    Given the checking class with "public static int F(int n) { var list = new System.Collections.Generic.List<int>(); for (int i = 0; i < n; ++i) list.Add(i); return list.Count == 0 ? -7 : list[0] + list.Count; }"
    When the checking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the checking C++ contains "list.empty()"
    And the checking program prints "-7" for 0
    And the checking program prints "2" for 2

  Scenario Outline: An index of 64 bits has one test
    Given the checking class with "public static int F(int n) { var data = new int[] { 3, 1, 4, 1, 5, 9, 2 }; return data[(long)n * 3]; }"
    When the checking class is translated to C++ for "<profile>" and compiled with g++
    Then the checking C++ contains "ply_at(data, n * 3LL)"
    And the object code calls no "ply_at"
    And the checking program prints "2" for 2
    And the checking program prints "index out of range" for 3
    And the checking program prints "index out of range" for -1
    And the checking program prints "index out of range" for 1431655766

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The class of the exception stays what it was
    Given the checking class with "public static int F(int n) { var data = new int[] { 3, 1, 4, 1, 5, 9, 2 }; try { return data[(long)n * 3]; } catch (System.OverflowException) { return -5; } catch (System.IndexOutOfRangeException) { return -6; } }"
    When the checking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the checking C++ contains "ply_at(data, n * 3LL)"
    And the checking program prints "1" for 1
    And the checking program prints "-6" for 1431655766
