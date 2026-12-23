@Layer.core
Feature: Floating-point domain

  For every floating-point variable the float-domain analysis (#347) knows the IEEE 754 classes it may be
  in, an interval that holds its values other than a NaN, and whether its finite values are integral, on
  every execution reaching a point. The sources are C# methods imported into the IR; facts are asked
  before the return, a comparison is decided where a variable is assigned it.

  Scenario Outline: Class facts with no fact about x
    Given the analysed C# method "public static double F(double x, int i, byte b) { <body> return r; }"
    When the float-domain analysis runs
    Then for "r": can be NaN is <nan>, can be negative zero is <negzero>, can be negative is <neg>

    Examples:
      | body                                                  | nan   | negzero | neg   |
      | double r = System.Math.Abs(x);                        | true  | false   | false |
      | double r = x * x;                                     | true  | false   | false |
      | double r = System.Math.Sqrt(x);                       | true  | true    | false |
      | double r = (double)i;                                 | false | false   | true  |
      | double a = (double)b; double r = System.Math.Sqrt(a); | false | false   | false |
      | double r = x + 1.0;                                   | true  | false   | true  |

  Scenario: A converted byte has an exact interval and is integral
    Given the analysed C# method "public static double F(byte b) { double r = (double)b; return r; }"
    When the float-domain analysis runs
    Then the interval of "r" is [0, 255] and "r" is integral
    And Decide for "r" <= 255.0 is True
    And Decide for IsNaN of "r" is False

  Scenario: An ordered comparison removes NaN on its true edge only
    Given the analysed C# method "public static bool F(double x) { if (x > 0.0) { bool e = x == x; return e; } bool f = x == x; return f; }"
    When Decide is called for the comparisons assigned to "e" and to "f"
    Then the answers are True and Unknown

  Scenario: An unknown value keeps every class
    Given the analysed C# method "public static double F(double x) { return x; }"
    When the float-domain analysis runs
    Then the float fact of "x" is Unknown
    And Decide for "x" == "x" is Unknown

  Scenario: Infinity minus infinity is accounted for
    Given the analysed C# method "public static double F(double x) { double a = 1.0 / x; double r = a - a; return r; }"
    When the float-domain analysis runs
    Then "r" can be NaN
