@EndToEnd @Layer.native
Feature: C++ keeps the array of a view across a call
  A function that is called may give a field, a global or an element another array while a view of the old one is in
  use. The old array is held beside the view, and a returned view of it is refused.

  Scenario: A called function replaces the field a view is made of
    Given the kept class "sealed class Box { private byte[] _a = new byte[2]; private void Grow() { this._a = new byte[4]; } public int G(int n) { Span<byte> p = this._a; this.Grow(); p[0] = (byte)n; return p[0] * 10 + p.Length; } } public static int F(int n) => new Box().G(n);"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 32 for 3 and 2 for 0

  Scenario: A called function that writes nothing holds nothing
    Given the kept class "sealed class Box { private byte[] _a = new byte[2]; private int Two() => 2; public int G(int n) { Span<byte> p = this._a; p[0] = (byte)n; return p[0] * this.Two(); } } public static int F(int n) => new Box().G(n);"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'p_array'

  Scenario: A view a method returns of a field that is replaced is refused
    Given the kept class "sealed class Box { private byte[] _a = new byte[2]; private void Grow() { this._a = new byte[4]; } private Span<byte> Row(int n) => this._a.AsSpan(n); public int G() { var p = this.Row(1); this.Grow(); return p.Length; } } public static int F(int n) => new Box().G() + n;"
    When the kept class is refused by C++
    Then the refusal names "PLY1450" and "a view a call makes of an array that is replaced meanwhile"

  Scenario Outline: A view a call returns of a new array is read before the array ends
    Given the kept class "static byte[] Made(int n) { var a = new byte[24]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i * 37 + n); return a; } static Span<byte> Of(byte[] a) { a[0] = 5; return a; } static int Sum(ReadOnlySpan<byte> x) { var s = 0; foreach (var b in x) s += b; return s; } public static int F(int n) => Sum(Of(Made(n)).Slice(0, 3)) * 1000 + Of(Made(n))[n];"
    When the kept class is translated to C++ with "--profile <profile>"
    Then the kept C++ contains 'of(ply_kept(made(n)))'
    And "F" of the kept C++ gives 122114 for 3 and 116005 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A new array a function writes and returns no view of stays in a variable
    Given the kept class "static byte[] Made(int n) { var a = new byte[4]; a[1] = (byte)n; return a; } static int Put(byte[] a) { a[0] = 5; return a[0] + a[1]; } public static int F(int n) => Put(Made(n));"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'ply_kept'
    And "F" of the kept C++ gives 8 for 3 and 5 for 0
