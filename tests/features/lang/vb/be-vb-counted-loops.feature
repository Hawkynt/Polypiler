@Layer.visualbasic
Feature: Counted loops in Visual Basic .NET
  A loop that counts a variable by a constant up or down to a bound that stays the same is For ... Next
  (#3536), which evaluates the bound once and runs the pass with it.

  Scenario: A loop over the elements of an array is For ... Next
    Given the C# function "static int F(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) { if (a[i] < 0) continue; s += a[i]; } return s; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "For i As Integer = 0 To a.Length - 1"
    And the file contains "Continue For"
    And called with 3, -1, 4 it returns 7

  Scenario: A loop whose bound changes stays a Do While
    Given the C# function "static int F(int[] a) { var n = a.Length; var s = 0; for (var i = 0; i < n; ++i) { n -= 1; s += 1; } return s; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "Do While i < n"
    And called with 1, 2, 3, 4, 5, 6 it returns 3
