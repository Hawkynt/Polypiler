@Layer.core
Feature: O0632 use a comparison as the number 0 or 1 instead of choosing between two constants
  Sources are imported into the current tree IR; the rule runs alone, for a target whose table takes a truth value as a number.

  Scenario: Counting positives
    Given the C# function "uint F(int[] a) { uint n = 0; for (var i = 0; i < a.Length; ++i) if (a[i] > 0) ++n; return n; }" for the target C++
    When it is optimized with only O0632 enabled
    Then the output contains "n += a[i] > 0;" and no "if ("
    And both versions give 2 for the elements 5, -5, 0 and 7

  Scenario: Counting positives in JavaScript
    Given the C# function "int F(int[] a) { var n = 0; for (var i = 0; i < a.Length; ++i) if (a[i] > 0) ++n; return n; }" for the target JavaScript
    When it is optimized with only O0632 enabled
    Then the output contains "n = (n + Number($get(a, i) > 0)) | 0;" and no "if ($get"
    And both versions give 2 for the elements 5, -5, 0 and 7

  Scenario: An arm with a call
    Given the C# function "int F(int[] a) { var n = 0; for (var i = 0; i < a.Length; ++i) n = a[i] > 0 ? n + 1 : Next(n); return n; } static int Next(int n) => n * 3;" for the target JavaScript
    When it is optimized with only O0632 enabled
    Then nothing is rewritten and the report is empty
    And both versions give 10 for the elements 5, -5, 0 and 7

  Scenario: A truth value added to a BigInt
    Given the C# function "long F(int[] a) { long n = 0; for (var i = 0; i < a.Length; ++i) if (a[i] > 0) ++n; return n; }" for the target JavaScript
    When it is optimized with only O0632 enabled
    Then nothing is rewritten and the report says "no conversion of a truth value to i64"
    And both versions give 2 for the elements 5, -5, 0 and 7

  Scenario: The switch
    Given the C# function "int F(int[] a) { var n = 0; for (var i = 0; i < a.Length; ++i) if (a[i] > 0) ++n; return n; }" for the target JavaScript
    When it is optimized with O0632 disabled
    Then nothing is rewritten and the report is empty
