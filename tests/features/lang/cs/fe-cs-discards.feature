@Layer.core
Feature: Discards in C# sources
  The C# frontend evaluates the value of an assignment to a discard where that does something, and leaves
  nothing of it where it does not (#2963).

  Scenario: A discarded call is still made in Python
    Given the file "Snippet.cs" with content "public static class Snippet { private static int _at; private static int Next() { _at += 1; return _at; } public static int F(int unused) { _ = unused; _ = Next(); return Next(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "    _next()"

  Scenario: A discarded tuple is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int a) { _ = (a, (int?)a); return a; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a tuple with an element of the type i32?"
