@EndToEnd @Layer.native
Feature: C++ tests a reference for null once
  A reference that was tested, or used, is not tested again until something may give its place another value.
  What was a null reference in the source still is one in C++.

  Scenario Outline: The first use of a parameter tests it, the others do not
    Given the referring class with "static int Raise(Cell c) { c.Value += 1; c.Value *= 2; return c.Value; } public static int F(int n) { var cell = new Cell(0, null); cell.Value = n; return Raise(n < 0 ? null : cell); }"
    When the referring class is translated to C++ for "<profile>" and compiled with g++
    Then the referring C++ contains "return c->value;"
    And the referring C++ contains "cell->value = n;"
    And the referring program prints "8" for 3
    And the referring program prints "null reference" for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A test in the source is the test
    Given the referring class with "static int Read(Cell c) { if (c == null) return -7; return c.Value; } public static int F(int n) => Read(n < 0 ? null : new Cell(n, null));"
    When the referring class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the referring C++ does not contain "ply_nonnull"
    And the referring program prints "5" for 5
    And the referring program prints "-7" for -1

  Scenario: A variable that is given another value is tested again
    Given the referring class with "static int Last(Cell c, int n) { for (int i = 0; i < n; ++i) c = c.Next; return c.Value; } public static int F(int n) => Last(new Cell(1, new Cell(2, null)), n);"
    When the referring class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the referring C++ contains "c = ply_nonnull(c)->next;"
    And the referring program prints "2" for 1
    And the referring program prints "null reference" for 2

  Scenario: A field a call may write is tested again
    Given the referring class with "static Cell held = new Cell(0, null); static void Drop(Cell c) { c.Next = null; } public static int F(int n) { held.Next = new Cell(n, null); int first = held.Next.Value; if (n > 4) Drop(held); return first + held.Next.Value; }"
    When the referring class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the referring program prints "6" for 3
    And the referring program prints "null reference" for 5
