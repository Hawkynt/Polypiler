@Layer.core
Feature: Option and result records in C# sources
  The C# frontend imports records without a parameter list, default values of positional parameters and
  required members; an attribute on a positional parameter is refused (#3608).

  Scenario: A record without a parameter list has a constructor that runs its initializers
    Given the file "Snippet.cs" with content "public sealed record Options { public int Window { get; init; } = 4096; } public static class Snippet { public static int F(int i) { var o = new Options { Window = i }; return o.Window + new Options().Window; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "4096"

  Scenario: A positional parameter that is left out has its default value
    Given the file "Snippet.cs" with content "public sealed record Step(int Length, int Distance = 77); public static class Snippet { public static int F(int i) { var s = new Step(i); return s.Length + s.Distance; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "77"

  Scenario: A positional parameter with an attribute is refused
    Given the file "Snippet.cs" with content "public sealed record Step([property: System.Obsolete] int Length); public static class Snippet { public static int F(int i) { var s = new Step(i); return i; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a positional parameter with a modifier or an attribute"
