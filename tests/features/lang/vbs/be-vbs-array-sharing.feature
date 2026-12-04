@EndToEnd @Layer.core
Feature: VBScript keeps an array shared by two variables
  An array is a reference in the IR, and VBScript copies an array on assignment (#1772). The VBScript
  backend writes a copy only where no run can tell it from sharing, and refuses every other copy with
  PLY2650, naming the copy. An array made by an expression has one owner and is assigned as it is.

  Scenario: A copy a change through the second variable would tell from sharing is refused
    Given the C# method body "var a = new int[2]; var b = a; b[0] = 7; return a[0];"
    When it is translated to VBScript
    Then the translation is refused with PLY2650 naming "the array a assigned to b"

  Scenario: An array made by an expression is assigned as it is
    Given the C# method body "var a = new int[2]; a[0] = 7; return a[0];"
    When it is translated to VBScript and run by cscript
    Then it prints 7 and no diagnostic is reported

  Scenario: A copy that is only read while its source does not change is written
    Given the C# method body "var a = new int[2]; a[0] = 7; var b = a; return b[0] + b.Length;"
    When it is translated to VBScript and run by cscript
    Then it prints 9 and no diagnostic is reported
