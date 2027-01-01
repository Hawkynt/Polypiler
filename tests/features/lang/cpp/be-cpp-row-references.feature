@EndToEnd @Layer.native
Feature: C++ names a row by a reference
  A variable that is given a row of an array of arrays once and only looks into it is a reference to the row,
  so that the row has one owner. A row that may be replaced while the variable lives keeps both of its names.

  Scenario Outline: A name of a row that is written through
    Given the C# class body "public static uint F(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var t = r[1]; t[0] ^= 9u; t[1] += r[1][0]; return r[1][0] * 100u + r[1][1]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "auto& t = r[1];"
    And the C++ does not contain "std::vector"
    And the program prints "1014" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A row of a parameter is written in the array of the caller
    Given the C# class body "static void Mix(uint[][] r, uint k) { for (var i = 0; i < 2; ++i) { var t = r[i]; t[0] += k; t[1] ^= t[0]; } } public static uint F(int i) { var r = new[] { new uint[i], new uint[i] }; Mix(r, 5u); Mix(r, 6u); return r[1][0] * 100u + r[0][1]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "auto& t"
    And the C++ does not contain "shared_ptr"
    And the program prints "1114" for 2

  Scenario: A row that is replaced while it has a name keeps the name
    Given the C# class body "static void Put(uint[][] r) { r[1] = new[] { 40u, 41u }; } public static uint F(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var t = r[1]; Put(r); t[0] += 5u; return t[0] * 100u + r[1][0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "auto& t"
    And the program prints "840" for 2

  Scenario Outline: A name of a list in a field is a reference to the field
    Given the C# class body "sealed class Box { private System.Collections.Generic.List<uint> _items = new System.Collections.Generic.List<uint>(); public void Put(uint v) { var t = _items; t.Add(v); t[0] += v; } public uint Sum() { var t = _items; var s = 0u; for (var i = 0; i < t.Count; ++i) s = s * 10u + t[i]; return s; } } public static uint F(int i) { var b = new Box(); b.Put((uint)i); b.Put(3u); return b.Sum(); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "auto& t = this->items;"
    And the C++ does not contain "std::shared_ptr<std::vector"
    And the program prints "73" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A list whose field gets another one keeps its name
    Given the C# class body "sealed class Box { private uint[] _items = { 1u, 2u }; private void Reset() { _items = new[] { 50u, 51u }; } public uint Old() { var t = _items; Reset(); t[0] += 5u; return t[0] * 100u + _items[0]; } } public static uint F(int i) => new Box().Old() + (uint)i;"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "auto& t"
    And the program prints "652" for 2
