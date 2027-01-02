@EndToEnd @Layer.go
Feature: Go backend: methods as function values
  A method of an object used as a function value is Go's method value, which holds the object it was made of. What
  the package gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Methods as values give what .NET gives
    Given the C# classes whose methods are used as function values
    When they are translated to Go for "<profile>"
    Then the package contains "a.asl"
    And every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A method of this is a method value and no closure
    Given the C# source "public sealed class A { private int _x = 3; private int Add(int v) => v + _x; private static int Twice(System.Func<int, int> f, int v) => f(f(v)); public int G(int n) => Twice(this.Add, n); }"
    When it is translated to Go for "go1.27"
    Then the package contains "aTwice(a.add, n)"
    And the package does not contain "func(v int32)"

  Scenario: A method whose string may be null is a value that takes a pointer
    Given a class whose method tests its string for null and is used as a function value
    When it is translated to Go for "go1.27"
    Then the package contains "func (a *A) Has(s2 *string) bool {"
    And the package contains ") func(*string) bool {"

  Scenario Outline: Function values of strings that may be null give what .NET gives
    Given the C# functions that take and give strings that may be null as values
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A class asks whether it was given a function
    Given a JavaScript class that asks whether it was given a function
    When it is translated to Go for "<profile>"
    Then the package contains "if each == nil {"
    And every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A function that never gives null is a string to its callers
    Given the C# source "public static class S { private static string Maybe(int n) => n > 0 ? "m" : null; private static string Name(int n) => "a" + n; public static int F(int n) { System.Func<int, string> f = Maybe; if (n > 2) f = Name; return f(n).Length; } public static string G(int n) { if (n > 3) n -= 3; return Name(n); } }"
    When it is translated to Go for "go1.27"
    Then the package contains "func name(n int32) *string {"
    And the package contains "func G(n int32) string {"
    And the package contains "return *name(n)"

  Scenario: A function value no null reaches holds strings
    Given the C# source "public static class S { private static string Name(int n) => "a" + n; public static int F(int n) { System.Func<int, string> f = Name; if (n > 2) f = k => "b"; return f(n).Length; } }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "*string"

  Scenario: An array that is never null is not checked
    Given the C# source "public static class S { private static int Len(int[] a) => a.Length; public static int F(int n) { System.Func<int[], int> f = Len; return f(new int[n]); } }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "plyNotNil"

  Scenario: A variable no closure writes is read in place
    Given the C# source "public static class S { private static int H(int a, int b) { while (a > b) a -= 9; return a; } public static int F(int n) { int x = n; if (n > 9) x = n * n; System.Func<int> g = () => { int t = 0; while (t * t < x) ++t; return t; }; return H(x + 1, g()) + H(x + 2, g()); } }"
    When it is translated to Go for "go1.27"
    Then the package contains "h(x+1, "
