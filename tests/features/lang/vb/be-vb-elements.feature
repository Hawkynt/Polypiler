@Layer.visualbasic
Feature: Elements and comparisons in Visual Basic .NET
  A loop over the elements of an array is For Each, and two integers widened from one type are compared
  as they are (#3551).

  Scenario: A loop over the elements of an array is For Each
    Given the C# function "static int F(int[] a) { var s = 0; foreach (var x in a) { if (x < 0) continue; s += x; } return s; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "For Each x As Integer In a"
    And the file contains "Continue For"
    And called with 3, -1, 4 it returns 7

  Scenario: Two bytes are compared as they are
    Given the C# function "static int F(int[] a) { var b = new byte[] { (byte)a[0], (byte)a[1] }; return b[0] == b[1] ? 1 : 0; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "If(b(0) = b(1), 1, 0)"
    And called with 257, 1 it returns 1

  Scenario: A loop that needs the index stays a counted loop
    Given the C# function "static int F(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) { var x = a[i]; s += x * i; } return s; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "For i As Integer = 0 To a.Length - 1"
    And called with 3, -1, 4 it returns 7
