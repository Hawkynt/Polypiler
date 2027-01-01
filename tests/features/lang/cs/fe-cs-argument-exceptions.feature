@Layer.core
Feature: Exceptions that name their parameter in C# sources
  The library exceptions of the IR know a message alone, so the C# frontend words the parameter, and the
  value it had, into the message as .NET does (#3039).

  Scenario: The message names the parameter in Python
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int level) => level > 9 ? throw new System.ArgumentException(\"Too high.\", nameof(level)) : level; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "Too high. (Parameter 'level')"

  Scenario: A parameter name that is computed is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(string name) => throw new System.ArgumentException(\"Too high.\", name); }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a parameter name that is no constant"
