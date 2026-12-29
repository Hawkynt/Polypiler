@EndToEnd @Layer.native
Feature: C++ reads an array through a read-only view
  A view that is only read is a std::span of constants. What it is made of is not written, so a parameter is
  a constant reference and a table a constant.

  Scenario Outline: A function that only copies from its parameters takes them as constants
    Given the viewing class "static int[] Join(int[] a, int[] b) { var r = new int[a.Length + b.Length]; a.AsSpan().CopyTo(r); b.AsSpan().CopyTo(r.AsSpan(a.Length)); return r; } public static int F(int n) { var j = Join(Join(new[] { n, 2 }, new[] { 3 }), new[] { 4, n }); return j[0] * 100 + j[2] * 10 + j.Length; }"
    When the viewing class is translated to C++ with "--profile <profile>"
    Then the viewing C++ contains 'join(const std::vector<std::int32_t>& a, const std::vector<std::int32_t>& b)'
    And the viewing C++ does not contain '[&]'
    And "F" of the viewing C++ gives 735 for 7 and 35 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table that is only copied from is a constant
    Given the viewing class "static readonly int[] Table = { 3, 1, 4, 1, 5 }; public static int F(int n) { var part = Table.AsSpan(n, 2).ToArray(); part[0] += 1; return part[0] * 10 + part[1]; }"
    When the viewing class is translated to C++ with "--profile cpp/cpp20"
    Then the viewing C++ contains 'constexpr std::array<std::int32_t, 5>'
    And "F" of the viewing C++ gives 41 for 0 and 25 for 3

  Scenario: A parameter that is written through a view is no constant
    Given the viewing class "static void Clear(int[] a, int at) { a.AsSpan(at).Fill(0); } public static int F(int n) { var a = new[] { 1, 2, 3 }; Clear(a, n); return a[0] * 100 + a[1] * 10 + a[2]; }"
    When the viewing class is translated to C++ with "--profile cpp/cpp20"
    Then the viewing C++ does not contain 'const std::vector<std::int32_t>&'
    And "F" of the viewing C++ gives 100 for 1 and 0 for 0
