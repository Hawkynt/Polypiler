@Layer.core
Feature: Several static classes in one C# source
  A module is one unit. The C# frontend takes the first public static class of a source as the host, whose
  members keep their names, and names the members of any other after their class as well (#2971).

  Scenario: The host reads a table and calls a method of another static class
    Given the file "Snippet.cs" with content "internal static class T { internal static readonly int[] Table = [4, 5]; internal static int G(int a) => Table[a]; } public static class Snippet { public static int F(int a) => T.G(a); }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out --opt none"
    Then the exit code is 0
    And the file "out/Snippet.mjs" contains "T_G("

  Scenario: A generic static class is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F() => 1; } internal static class T<X> { }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "a generic class"
