@EndToEnd @Layer.native
Feature: C++ keeps the array a view is made of
  A std::span owns nothing. An array that nothing else keeps while a view of it is in use is held in a variable
  beside the view.

  Scenario Outline: A view of a new array reads what the program wrote
    Given the kept class "public static int F(int n) { Span<byte> p = new byte[n]; for (var i = 0; i < n; ++i) p[i] = (byte)(i + 1); var s = 0; foreach (var b in p) s = s * 3 + b; return s; }"
    When the kept class is translated to C++ with "--profile <profile>"
    Then the kept C++ contains 'std::vector<std::uint8_t> p_array = ply_new_array<std::uint8_t>(n);'
    And "F" of the kept C++ gives 18 for 3 and 0 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A view that takes over another one keeps its array
    Given the kept class "public static int F(int n) { Span<int> before = new int[2]; for (var i = 1; i <= n; ++i) { Span<int> row = new int[2]; row[0] = before[1] + i; row[1] = before[0] * 2 + 1; before = row; } return before[0] * 100 + before[1]; }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 607 for 3 and 0 for 0

  Scenario: The stack or a new array
    Given the kept class "public static int F(int n) { Span<byte> p = n <= 4 ? stackalloc byte[n] : new byte[n]; p.Fill(7); return p[n - 1] * 100 + p.Length; }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 704 for 4 and 705 for 5

  Scenario: A view of an array that is kept gets no variable beside it
    Given the kept class "static int Sum(int[] a) { ReadOnlySpan<int> p = a; var s = 0; foreach (var x in p.Slice(1)) s += x; return s; } public static int F(int n) => Sum(new[] { n, 2, n });"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'p_array'
    And "F" of the kept C++ gives 5 for 3 and 2 for 0

  Scenario: A returned view of an array of the function is refused
    Given the kept class "static ReadOnlySpan<byte> Made(int n) { var r = new byte[n]; r[0] = 5; return r; } public static int F(int n) => Made(n)[0];"
    When the kept class is refused by C++
    Then the refusal names "PLY1450" and "a returned view of an array made in the function"
