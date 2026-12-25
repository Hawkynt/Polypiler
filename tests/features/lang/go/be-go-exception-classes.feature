@EndToEnd @Layer.go
Feature: Go backend: exception classes of the module
  An exception class the module declares is a struct with the method Error, thrown as the pointer it is held
  through and caught by a type assertion. The values are .NET's, of the C# compiler's build of the same source.

  Scenario Outline: Exceptions of the module give what .NET gives
    Given the C# exception classes thrown, caught, tested and cast
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives
    And "Uncaught" of 2 panics with "end at 5"

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A clause for a class is a type assertion
    Given the C# source "public sealed class E : System.Exception { public E(string m) : base(m) { } } public static class S { public static int F(int k) { try { if (k > 1) throw new E(\"a\"); return 10 / k; } catch (E) { return -1; } } }"
    When it is translated to Go for "go1.27"
    Then the package contains "err.(*E)"
    And the package contains "return &E{message: m}"

  Scenario Outline: What Go cannot tell is refused
    Given the C# source "<source>"
    When it is checked for Go
    Then it is refused with "<code>"

    Examples:
      | source                                                                                                                                                                                                                          | code    |
      | public sealed class E : System.Exception { } public static class S { public static int F(int k) { try { if (k > 1) throw new E(); return k; } catch (System.FormatException) { return 1; } catch (E) { return 2; } } }              | PLY2160 |
      | public class A : System.Exception { } public sealed class B : A { } public static class S { public static void F() { throw new B(); } }                                                                                          | PLY2151 |
