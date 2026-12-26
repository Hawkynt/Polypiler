@Layer.visualbasic
Feature: Assignments inside a statement in Visual Basic .NET
  An assignment used as a value is a statement of its own (#3632) where it is the first thing its statement
  evaluates, and a helper that takes the variable by reference elsewhere.

  Scenario: An assignment evaluated first stands in front of its statement
    Given the C# function "static int F(int[] a) { int t; return (t = a[1] * 2) > 6 ? t : -t; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "= a(1) * 2"
    And the file contains no "PlyBind"
    And called with 5, 4 it returns 8

  Scenario: An assignment that is not always evaluated keeps its place
    Given the C# function "static int F(int[] a) { var t = 1; var r = a[0] > 3 && (t = a[1]) > 6 ? 100 : 0; return r + t; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "PlyBind"
    And called with 5, 9 it returns 109
    And called with 2, 9 it returns 1
