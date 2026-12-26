@Layer.visualbasic
Feature: Text constants in Visual Basic .NET
  A character that has no place in a literal is a name or ChrW of its code (#3631), both constant expressions.

  Scenario: A line feed and a symbol are constants
    Given the C# function "static int F(int[] a) { const string s = "a\n\u20AC"; return s.Length * 10000 + s[2]; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "vbLf & ChrW(8364)"
    And the file contains "Imports Microsoft.VisualBasic"
    And the file contains no "PlyChr"
    And called with 1 it returns 38364

  Scenario: Printable ASCII stays a literal and needs no import
    Given the C# function "static int F(int[] a) { var s = "abc"; return s[a[0]]; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains no "ChrW"
    And the file contains no "Imports"
    And called with 1 it returns 98
