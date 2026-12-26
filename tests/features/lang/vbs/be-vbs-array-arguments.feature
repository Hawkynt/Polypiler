@EndToEnd @Layer.core
Feature: Arrays passed to a function in VBScript
  VBScript passes the property of an object as a temporary, and an array with a view lives in one: what
  the function stores reaches the caller all the same (#3468). A parameter the function gives another
  array leaves the caller's variable alone (#3469). A view, a closure or a structure that holds the
  array sees the stores too, whoever makes them (#3386, #3441, #3474).

  Scenario Outline: A function changes an array, or replaces its parameter
    Given a C# class with the members "<members>" and a function F with the body "<body>"
    When it is translated to VBScript and called under cscript
    Then cscript answers "<answer>"

    Examples:
      | members                                                                              | body                                                                                                                                   | answer |
      | static void Set(int[] a) { a[0] = 7; }                                               | var a = new int[] { 1, 2 }; var s = a.AsSpan(); Set(a); return s[0] * 10 + a[0];                                                       | 77     |
      | static void Set(int[] a) { a[0] = 7; throw new InvalidOperationException(); }        | var a = new int[] { 1, 2 }; var s = a.AsSpan(); try { Set(a); } catch (InvalidOperationException) { return s[0]; } return 0;           | 7      |
      | static void Swap(int[] a) { a = new int[] { 9, 9 }; a[0] = 6; }                      | var a = new int[] { 1, 2 }; Swap(a); return a[0];                                                                                      | 1      |

  Scenario: A lambda's parameter that is changed and replaced is refused
    Given a C# class with the members "" and a function F with the body "Func<int[], int> f = a => { a[0] = 7; a = new int[] { 3 }; return a[0]; }; return f(new int[] { 1 });"
    When it is translated to VBScript
    Then the translation is refused with PLY2650
