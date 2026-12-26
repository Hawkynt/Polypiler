@Layer.core
Feature: Casts to spans in C# sources
  A cast to a span or a memory is the view the conversion without the cast makes (#3403).

  Scenario: A cast from an array to a read-only span is a view
    Given the file "Cast.cs" with content "using System; public static class Cast { public static int First(int i) { int[] t = { 1, 2, 3 }; return ((ReadOnlySpan<int>)t)[i]; } }"
    When I run "polypiler translate Cast.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/cast.py" contains "return _ply_view_of(t)[_ply_index(i)]"

  Scenario: A cast to a span of characters is refused
    Given the file "Cast.cs" with content "using System; public static class Cast { public static int L(string s) => ((ReadOnlySpan<char>)s).Length; }"
    When I run "polypiler translate Cast.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "System.ReadOnlySpan<char>"
