@EndToEnd @Layer.go
Feature: Go backend: equality of records
  Two objects of a record class are equal where their fields are, and two nulls are; any other class is
  compared by identity. The values are .NET's, of the C# compiler's build of the same source.

  Scenario Outline: Records are equal where .NET says so
    Given the C# records and functions that compare them
    When they are translated to Go for "<profile>"
    Then the package contains "a == b || a != nil && b != nil && *a == *b"
    And every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A class that is no record is compared by identity
    Given the C# source "public sealed class Step { public int A; } public static class S { public static bool Same(Step a, Step b) => a == b; }"
    When it is translated to Go for "go1.27"
    Then the package contains "return a == b"
    And the package does not contain "plyEqual"

  Scenario: A record that holds an exception is refused
    Given a record with a field that is an exception
    When it is checked for Go
    Then it is refused with "PLY2151"

  Scenario Outline: A list is searched by the equality of its elements
    Given the C# lists and functions that search them
    When they are translated to Go for "<profile>"
    Then the package contains "if plyEqualStep(x, "
    And every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A search among records with a field that is an exception is refused
    Given a list of records with a field that is an exception
    When it is checked for Go
    Then it is refused with "PLY2151"
