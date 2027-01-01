@Layer.core
Feature: Dictionaries of references in C# sources
  TryGetValue of a dictionary of arrays, strings or collections is taken where nothing reads the value of a
  missing key, which .NET sets to null (#3745).

  @EndToEnd
  Scenario: A list is made where the key is missing
    Given the C# method "public static int F(int n) { var d = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<int>>(); for (var i = 0; i < 5; ++i) { if (!d.TryGetValue(i % n, out var l)) { l = new System.Collections.Generic.List<int>(); d[i % n] = l; } l.Add(i); } return d.Count * 10 + d[0].Count; }"
    When it is translated and node calls F(3)
    Then the result is 32

  Scenario: The array of a missing key is refused where it is read
    Given the file "Snippet.cs" with content "using System; using System.Collections.Generic; public static class Snippet { public static bool F(int n) { var d = new Dictionary<int, int[]>(); if (d.TryGetValue(n, out var a)) return true; return a == null; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "TryGetValue of an array that is read where the key is missing"
