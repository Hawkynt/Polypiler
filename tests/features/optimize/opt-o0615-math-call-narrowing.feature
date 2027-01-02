@Layer.core
Feature: O0615 call the single-precision math function when only a single-precision result is kept
  Sources are imported into the current tree IR; the rule runs alone, for a target with single-precision functions, and the result is written as C++.

  Scenario: A single-precision square root
    Given the C# function "float F(float x) => (float)System.Math.Sqrt(x);"
    When it is optimized with only O0615 enabled
    Then the C++ output contains "return std::sqrt(x);" and no "double"
    And both versions give the same bits for 2, 0.1, -1, 1E-45 and 3.4028235E+38

  Scenario: The sine keeps its double
    Given the C# function "float F(float x) => (float)System.Math.Sin(x);"
    When it is optimized with only O0615 enabled
    Then nothing is rewritten and the report says "not applied: Sin: not exact"

  Scenario: A root used before it is rounded
    Given the C# function "float F(float x) => (float)(System.Math.Sqrt(x) * 2.0);"
    When it is optimized with only O0615 enabled
    Then nothing is rewritten and the report is empty

  Scenario: The size of a number that may be a signalling NaN
    Given the C# function "float F(float x) => (float)System.Math.Abs((double)x);"
    When it is optimized with only O0615 enabled
    Then nothing is rewritten and the report says "Abs: a signalling NaN would stay one"

  Scenario: The switch
    Given the C# function "float F(float x) => (float)System.Math.Sqrt(x);"
    When it is optimized with O0615 disabled
    Then nothing is rewritten and the report is empty
