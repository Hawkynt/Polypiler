@EndToEnd @Layer.core
Feature: VBScript keeps an array shared by two variables
  An array is a reference in the IR, and VBScript copies an array on assignment (#1772). The VBScript
  backend writes a copy where no run can tell it from sharing, shares an array that is aliased and
  changed through a ply_Arr holder (#1785), and refuses the copies it cannot share with PLY2650,
  naming the copy. An array made by an expression has one owner and is assigned as it is.

  Scenario: An array aliased and changed through the second variable is shared
    Given the C# method body "var a = new int[2]; var b = a; b[0] = 7; return a[0];"
    When it is translated to VBScript and run by cscript
    Then it prints 7 and no diagnostic is reported

  Scenario Outline: A closure, a view and a structure see the change too
    Given the C# method body "<body>"
    When it is translated to VBScript and run by cscript
    Then it prints 7 and no diagnostic is reported

    Examples:
      | body                                                                                                 |
      | var a = new int[2]; System.Func<int> g = () => a[0]; var b = a; b[0] = 7; return g();                |
      | var a = new int[2]; var b = a; var s = System.MemoryExtensions.AsSpan(b); s[0] = 7; return a[0];     |
      | var a = new int[2]; var t = (a, 1); a[0] = 7; return t.Item1[0];                                     |

  Scenario Outline: A loop over a sequence sees the array as it is then
    Given the C# method body "<body>"
    When it is translated to VBScript and run by cscript
    Then it prints <value> and no diagnostic is reported

    Examples:
      | body                                                                                                                                                                                    | value |
      | var a = new int[2]; System.Collections.Generic.IEnumerable<int> q = a; a[0] = 7; var n = 0; foreach (var x in q) n += x; return n;                                                      | 7     |
      | var a = new int[] { 1, 2 }; System.Collections.Generic.IEnumerable<int> q = a; var n = 0; foreach (var x in q) { a[1] = 9; n = n * 10 + x; } return n;                                  | 19    |

  Scenario Outline: A function value changes the array it is given
    Given the C# method body "<body>"
    When it is translated to VBScript and run by cscript
    Then it prints 7 and no diagnostic is reported

    Examples:
      | body                                                                                                                                                                                                              |
      | var a = new int[2]; var b = a; System.Action<int[]> w = p => { p[0] = 7; }; w(b); return a[0];                                                                                                                    |
      | System.Func<int[], int> g = a => { var b = a; b[0] = 7; return a[0]; }; return g(new int[2]);                                                                                                                     |
      | var a = new int[2]; System.Func<int[]> g = () => a; g()[0] = 7; return a[0];                                                                                                                                      |
      | System.Func<int[], int> g = a => { System.Collections.Generic.IEnumerable<int> q = a; a[0] = 7; var n = 0; foreach (var x in q) n += x; return n; }; return g(new int[2]);                                        |

  Scenario: A shared array given to a function of another script is refused
    Given the C# class body "public static int F(System.Action<int[]> w) { var a = new int[2]; var b = a; b[0] = 1; w(b); return a[0]; }"
    When it is translated to VBScript
    Then the translation is refused with PLY2650 naming "the shared array b passed to a function value"

  Scenario: An array made by an expression is assigned as it is
    Given the C# method body "var a = new int[2]; a[0] = 7; return a[0];"
    When it is translated to VBScript and run by cscript
    Then it prints 7 and no diagnostic is reported

  Scenario: A copy that is only read while its source does not change is written
    Given the C# method body "var a = new int[2]; a[0] = 7; var b = a; return b[0] + b.Length;"
    When it is translated to VBScript and run by cscript
    Then it prints 9 and no diagnostic is reported
