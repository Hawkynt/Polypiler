@EndToEnd @Layer.native
Feature: C++ compares records and numbers as .NET does
  Two records are equal where their fields are, and a NaN equals a NaN by Equals, also where a list is searched.

  Scenario Outline: A record in a list is found by its fields
    Given the C# class body "sealed record P(int X, double Y); public static int F(int i) { var l = new System.Collections.Generic.List<P> { new P(1, 2.0), new P(3, double.NaN) }; return l.IndexOf(new P(i, double.NaN)); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "1" for 3
    And the program prints "-1" for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An object of a class that is no record is found by itself
    Given the C# class body "sealed class P { public int X; public P(int x) => X = x; } public static int F(int i) { var l = new System.Collections.Generic.List<P> { new P(i) }; return l.IndexOf(new P(i)); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "-1" for 1
