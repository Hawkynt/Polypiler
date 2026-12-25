@Layer.core
Feature: Collections created with a capacity in C# sources
  The C# frontend drops a capacity no program can observe, keeps the check .NET makes where it may be
  negative, and refuses one it cannot check in its place (#3045).

  Scenario: A list as long as an array needs no check in Python
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static byte[] F(byte[] d) { var o = new List<byte>(d.Length); foreach (var b in d) o.Add(b); return o.ToArray(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "o: list[int] = []"

  Scenario: A capacity that may be negative and is taken only sometimes is refused
    Given the file "Snippet.cs" with content "using System.Collections.Generic; public static class Snippet { public static int F(int n) { var o = n > 5 ? new List<int>(n * 2) : new List<int>(); return o.Count; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "with a capacity that may be negative"
