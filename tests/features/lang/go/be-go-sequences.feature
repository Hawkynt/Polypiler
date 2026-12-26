@EndToEnd @Layer.go
Feature: Go backend: lazy sequences
  An iterator method and a generator are iterators of Go, and a loop over one a range clause, or below Go 1.23 the
  call of the iterator with the body of the loop. What the package gives is what .NET and node give.

  Scenario Outline: Every iterator method gives what .NET gives
    Given the C# fixture of iterator methods
    When it is translated to Go for "<profile>"
    Then every call gives what the source gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Every loop over a sequence gives what .NET gives
    Given the C# loops over sequences of every kind
    When they are translated to Go for "<profile>"
    Then every call gives what the source gives

    Examples:
      | profile |
      | go1.18  |
      | go1.22  |
      | go1.27  |

  Scenario Outline: Every generator gives what node gives
    Given the JavaScript <generators>
    When they are translated to Go for "go1.27"
    Then every call gives what the source gives

    Examples:
      | generators                                      |
      | fixture of generators                           |
      | generator objects that several loops go on with |

  Scenario: An iterator method is a Go iterator
    Given the C# source "using System.Collections.Generic; public static class S { public static IEnumerable<int> Up(int n) { for (var i = 1; i <= n; ++i) yield return i; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "func Up(n int32) iter.Seq[int32] {"

  Scenario: A generator object kept in a variable is refused below Go 1.23
    Given the JavaScript source "function* up(n) { for (let i = 0; i < n; i++) yield i; } export function f() { const g = up(3); let s = 0; for (const v of g) { s += v; break; } for (const v of g) s += v; return s; }"
    When it is translated to Go for "go1.22"
    Then the translation is refused with "PLY2151"
