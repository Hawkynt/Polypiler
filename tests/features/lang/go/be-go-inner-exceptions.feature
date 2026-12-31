@EndToEnd @Layer.go
Feature: Go backend: inner exceptions
  An exception made because of another gives it with the method Unwrap, which Go's package errors calls. The
  values are .NET's, of the C# compiler's build of the same source.

  Scenario Outline: Inner exceptions are what .NET gives
    Given the C# exceptions <source>
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | source                              | profile |
      | with inner exceptions               | go1.18  |
      | with inner exceptions               | go1.27  |
      | with inner exceptions told by class | go1.18  |
      | with inner exceptions told by class | go1.27  |

  Scenario: The inner exception is what errors.Unwrap gives
    Given the C# source "public static class S { public static bool F(System.Exception e) => e.InnerException == null; public static void G(string m, System.Exception e) { throw new System.Exception(m, e); } }"
    When it is translated to Go for "go1.27"
    Then the package contains "errors.Unwrap("
    And the package contains "panic(&plyCausedError{error: errors.New("

  Scenario: What an error of the host wraps is no inner exception
    Given a module with files that makes an Exception with an inner exception
    When it is translated to Go for "go1.27"
    Then "Inner" of the path "/nowhere/x" gives false
    And "Own" gives true

  Scenario: The inner exception of an I/O error stays refused
    Given a module with files that makes an IoError with an inner exception
    When it is checked for Go
    Then it is refused with "PLY2151"
    And it is refused with "the inner exception of an IoError"
