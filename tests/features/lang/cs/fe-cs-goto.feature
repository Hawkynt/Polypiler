@Layer.core
Feature: Jumps of goto in C# sources
  A jump forward to a label or to another section of a switch becomes structured statements (#3234).

  Scenario: Sections that go to the next are tests of the value
    Given the file "Snippet.cs" with content "public static class Snippet { public static uint F(byte[] tail) { uint k = 0; switch (tail.Length) { case 3: k = (uint)tail[2] << 16; goto case 2; case 2: k ^= (uint)tail[1] << 8; goto case 1; case 1: k ^= tail[0]; break; } return k; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains ">= 2"

  Scenario: A goto out of nested loops leaves them
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int[] a) { var at = -1; for (var i = 0; i < a.Length; ++i) for (var j = 0; j < i; ++j) if (a[i] == a[j]) { at = i; goto done; } done: return at; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0

  Scenario: A goto backwards is refused by name
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { again: n -= 3; if (n > 0) goto again; return n; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a goto backwards"
