@Layer.core
Feature: Patterns that name the value they test in C# sources
  A pattern can give an optional value or a reference a name where it matches (#4524).

  @EndToEnd
  Scenario: The value of an optional result gets a name
    Given the C# method "private static int? Half(int n) => n % 2 == 0 ? n / 2 : null; public static int F(int n) => Half(n) is { } h && h > 2 ? h * 10 : Half(n + 1) is int g ? g : -1;"
    When it is translated and node calls F(8)
    Then the result is 40

  Scenario: A pattern variable that is assigned is refused
    Given the file "Other.cs" with content "public static class Other { public static int F(int n) { int? d = n; if (d is { } e) { e += 1; return e; } return 0; } }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "a pattern variable that is written"
