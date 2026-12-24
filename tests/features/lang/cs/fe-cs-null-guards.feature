@Layer.core
Feature: ArgumentNullException in C# sources
  The C# frontend writes ArgumentNullException.ThrowIfNull as the check it makes and has the module declare
  the class it throws; a source that names the class anywhere else is refused (#2957).

  Scenario: A guard is the check it makes in Python
    Given the file "Snippet.cs" with content "public static class Snippet { public static int Count(byte[] data) { System.ArgumentNullException.ThrowIfNull(data); return data.Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "if data is None:"

  Scenario: A handler of the class is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F() { try { return 1; } catch (System.ArgumentNullException) { return 2; } } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the library exception class ArgumentNullException"
