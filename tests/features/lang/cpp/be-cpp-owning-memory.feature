@EndToEnd @Layer.native
Feature: C++ keeps the array of a memory
  A Memory<T> may outlive the statement, the variable and the field its array was in. In C++ it shares the array.

  Scenario Outline: A memory in a field keeps an array nothing else names
    Given the kept class "sealed class Box { private Memory<byte> _m; public Box(int n) { this._m = new byte[n]; } public int G(int n) { this._m.Span[0] = (byte)n; return this._m.Span[0] * 10 + this._m.Length; } } public static int F(int n) => new Box(n + 2).G(n);"
    When the kept class is translated to C++ with "--profile <profile>"
    Then "F" of the kept C++ gives 35 for 3 and 2 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A memory a method returns keeps the array the method made
    Given the kept class "static ReadOnlyMemory<byte> Made(int n) { var r = new byte[n + 2]; r[1] = 7; return r; } public static int F(int n) { var m = Made(n).Slice(1); return m.Span[0] * 10 + m.Length; }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 74 for 3 and 71 for 0

  Scenario: A span of a memory that is replaced reads the old array
    Given the kept class "sealed class Box { private Memory<int> _m = new int[2]; private void Next() { this._m = new int[5]; } public int G(int n) { var s = this._m.Span; this.Next(); s[1] = n; return s[1] * 10 + s.Length + this._m.Length; } } public static int F(int n) => new Box().G(n);"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 37 for 3 and 7 for 0

  Scenario: A memory read where it is made shares nothing
    Given the kept class "static int[] Tail(int[] a) => a.AsMemory(1).ToArray(); public static int F(int n) => Tail(new[] { 9, n, 4 })[0];"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'shared_ptr'
    And "F" of the kept C++ gives 3 for 3 and 0 for 0

  Scenario: A returned span of a memory of the function is refused
    Given the kept class "static ReadOnlySpan<byte> Made(int n) { ReadOnlyMemory<byte> m = new byte[n]; return m.Span; } public static int F(int n) => Made(n).Length;"
    When the kept class is refused by C++
    Then the refusal names "PLY1450" and "a returned view of an array made in the function"
