@EndToEnd @Layer.go
Feature: Go backend: resource scopes
  A resource scope of the source is a deferred call of the function or of a function literal. What the package
  gives is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Every resource scope gives what .NET gives
    Given the C# fixture of resource scopes
    When it is translated to Go for "<profile>"
    Then the package contains "defer first.Dispose()"
    And every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Every kind of resource is disposed as .NET disposes it
    Given the C# resources of every kind
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A resource that may be null is tested before it is deferred
    Given the C# source "public sealed class R : System.IDisposable { public int N; public void Dispose() { this.N++; } } public static class S { public static int F(R r) { using (var held = r) { return 1; } } }"
    When it is translated to Go for "go1.27"
    Then the package contains "if held != nil {"
    And the package contains "defer held.Dispose()"

  Scenario: A receiver that may be null and is not tested is not evaluated early
    Given the C# source "public sealed class R { public int N; public void Close() { this.N++; } } public static class S { public static int F(R r) { try { return 1; } finally { r.Close(); } } }"
    When it is translated to Go for "go1.27"
    Then the package contains "defer func() {"
    And the package does not contain "defer r.Close()"
