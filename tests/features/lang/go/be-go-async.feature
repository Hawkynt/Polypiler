@EndToEnd @Layer.go
Feature: Go backend: async functions
  An async function whose tasks are awaited where they are made is an ordinary function of Go: an awaited call is a
  call, a fault a panic. What a call gives is what awaiting it gives in .NET, or in node.

  Scenario Outline: Async functions give what .NET gives
    Given the C# async functions
    When they are translated to Go for "<profile>"
    Then every call gives what awaiting it gives in .NET

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: The async fixture gives what .NET gives
    Given the C# fixture "Pipeline.cs"
    When it is translated to Go for "go1.27"
    Then every call gives what awaiting it gives in .NET

  Scenario: The async functions of JavaScript give what node gives
    Given the JavaScript fixture "pipeline.mjs"
    When it is translated to Go for "go1.27"
    Then every call gives what awaiting it gives in node

  Scenario: An awaited call is a call
    Given the C# source "public static class S { private static async System.Threading.Tasks.Task<int> Low(int x) { while (x > 9) x -= 9; return await System.Threading.Tasks.Task.FromResult(x); } public static async System.Threading.Tasks.Task<int[]> Two(int a, int b) => await System.Threading.Tasks.Task.WhenAll(Low(a), Low(b)); }"
    When it is translated to Go for "go1.27"
    Then the package contains "return []int32{low(a), low(b)}"
    And the package does not contain "go func"

  Scenario: A write behind a call that may fault is refused
    Given a WhenAll with an argument that writes a global behind a call that may fault
    When it is checked for Go
    Then it is refused with "PLY2170"
