@Layer.visualbasic
Feature: Steps inside a statement in Visual Basic .NET
  A step of a variable inside a statement is a statement of its own (#3537) where nothing can tell the
  difference, and a helper that takes the variable by reference elsewhere.

  Scenario: A step behind an index follows its statement
    Given the C# function "static int F(int[] a) { var b = new int[a.Length]; var i = 0; var o = 0; while (i < a.Length) b[o++] = a[i++] * 2; return b[0] * 100 + o; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "o += 1"
    And the file contains no "PlyStep"
    And called with 3, 1 it returns 602

  Scenario: A step that a catch clause can see keeps its place
    Given the C# function "static int F(int[] a) { var i = 0; try { a[i++] = a[9]; } catch (System.IndexOutOfRangeException) { } return i; }"
    When it is translated to Visual Basic "vbnet/vb16.9"
    Then the file contains "PlyStep"
    And called with 5 it returns 1
