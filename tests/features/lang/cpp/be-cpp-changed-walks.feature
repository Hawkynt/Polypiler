@EndToEnd @Layer.native
Feature: C++ walks a collection its loop body changes as the source does
  A loop of JavaScript goes on to what its body adds; one of C# ends with an exception at the step behind a change.
  The iterators of a vector do neither: they end with its first reallocation. A change its length does not tell is refused.

  Scenario Outline: A list that is shortened while it is walked ends the loop with the exception of .NET
    Given the walking C# class body "public static int F(int n) { var l = new List<int>(); l.Add(n); l.Add(2); var s = 0; try { foreach (var x in l) { s = s * 10 + x; l.RemoveAt(0); } } catch (InvalidOperationException) { s = -s; } return s; }"
    When the walking module is translated to C++ for "<profile>"
    Then the walking C++ contains "ply_checked_walk(l)"
    And "f" of the walking C++ gives -3 for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: A list that grows while it is walked gives the values of node
    Given the walking JavaScript module "export function f(n) { const l = [1, 2, 3]; let s = 0; for (const x of l) { s = (s * 7 + x) | 0; if (l.length < n) l.push(x + 1); } return s; }"
    When the walking module is translated to C++ for "<profile>"
    Then the walking C++ contains "ply_live_walk(l)"
    And "f" of the walking C++ gives -709834490 for 40

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A list another one is filled from is walked as it was
    Given the walking JavaScript module "export function f(n) { const l = [n]; l.push(2); const r = []; for (const x of l) r.push(x + 1); return r.length; }"
    When the walking module is translated to C++ for "cpp/cpp20"
    Then the walking C++ does not contain "ply_live_walk"
    And "f" of the walking C++ gives 2 for 5

  Scenario: A loop that writes an element of its list is refused
    Given the walking C# class body "public static int F(int n) { var l = new List<int>(); l.Add(n); foreach (var x in l) l[0] = x + 1; return l[0]; }"
    When the walking module is translated to C++ for "cpp/cpp20"
    Then the walking translation fails with "PLY1450" and "a loop over a list<i32>"
