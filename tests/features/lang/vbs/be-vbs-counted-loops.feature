@EndToEnd @Layer.core
Feature: Counted loops in VBScript
  A loop that counts a variable by a constant up or down to a bound that does not change is a
  For ... Next (#3466). VBScript evaluates the bound once, so any other loop stays a Do While.

  Scenario: A loop over the elements of an array is For ... Next
    Given the C# function "static int F() { var a = new int[] { 3, -1, 4 }; var s = 0; for (var i = 0; i < a.Length; ++i) { if (a[i] < 0) continue; s += a[i]; } return s; }"
    When it is translated to VBScript and run by cscript
    Then the script contains "For i = 0 To UBound(a)"
    And cscript answers "7"

  Scenario: A loop whose bound changes stays a Do While
    Given the C# function "static int F() { var n = 6; var s = 0; for (var i = 0; i < n; ++i) { n -= 1; s += 1; } return s; }"
    When it is translated to VBScript and run by cscript
    Then the script contains "Do While"
    And the script does not contain "For i"
    And cscript answers "3"
