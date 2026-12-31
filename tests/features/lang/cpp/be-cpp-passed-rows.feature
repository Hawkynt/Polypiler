@EndToEnd @Layer.native
Feature: C++ passes a row by the reference that names it
  A variable that is given a row of an array of arrays stays a reference to the row where it is passed to a function
  that only works with its elements. A row that the function keeps or replaces keeps both of its names.

  Scenario Outline: Two rows are mixed by a function
    Given the C# class body "static void Mix(uint[] a, uint[] b) { for (var k = 0; k < 2; ++k) { a[0] += b[1]; b[1] ^= a[0]; } } public static uint F(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var s = r[0]; var t = r[1]; Mix(s, t); Mix(t, s); return r[0][0] * 1000u + r[0][1] * 100u + r[1][0] * 10u + r[1][1]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "auto& t = r[1];"
    And the C++ does not contain "std::vector"
    And the program prints "9230" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A row that the function keeps has two names
    Given the C# class body "static void Keep(System.Collections.Generic.List<uint[]> l, uint[] a) { l.Add(a); } public static uint F(int i) { var l = new System.Collections.Generic.List<uint[]>(); var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var t = r[1]; Keep(l, t); t[0] += 5u; return l[0][0] * 100u + r[1][0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "auto& t"
    And the program prints "808" for 2

  Scenario: A row that the function replaces in its container has two names
    Given the C# class body "static void Put(uint[][] r, uint[] a) { r[1] = new[] { 40u, 41u }; a[0] += 5u; } public static uint F(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var t = r[1]; Put(r, t); return t[0] * 100u + r[1][0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "auto& t"
    And the program prints "840" for 2
