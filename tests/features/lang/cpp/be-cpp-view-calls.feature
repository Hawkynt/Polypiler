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
