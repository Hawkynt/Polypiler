@Layer.core
Feature: InvalidDataException in C# sources
  No operation of the IR throws System.IO.InvalidDataException. The C# frontend has the module declare it,
  and refuses the exception classes a host operation may throw (#2913).

  Scenario Outline: A decoder that throws it has an exception class of that name
    Given the file "Snippet.cs" with content "public static class Snippet { public static int First(byte[] d) => d.Length > 0 ? d[0] : throw new System.IO.InvalidDataException(\"empty\"); }"
    When I run "polypiler translate Snippet.cs --from csharp --to <to> --output out"
    Then the exit code is 0
    And the file "<file>" contains "<text>"

    Examples:
      | to         | file               | text                                                               |
      | python     | out/snippet.py     | class InvalidDataException(Exception):                             |
      | javascript | out/Snippet.mjs    | class InvalidDataException extends Error                           |
      | csharp     | out/Snippet.cs     | sealed class InvalidDataException : global::System.Exception       |

  Scenario: Perl throws an exception of that name
    Given the file "Snippet.cs" with content "public static class Snippet { public static int First(byte[] d) => d.Length > 0 ? d[0] : throw new System.IO.InvalidDataException(\"empty\"); }"
    When I run "polypiler translate Snippet.cs --from csharp --to perl --output out"
    Then the exit code is 0
    And the file "out/lib/Snippet.pm" contains "InvalidDataException"

  Scenario: Rust throws an exception of that name
    Given the file "Snippet.cs" with content "public static class Snippet { public static int First(byte[] d) => d.Length > 0 ? d[0] : throw new System.IO.InvalidDataException(\"empty\"); }"
    When I run "polypiler translate Snippet.cs --from csharp --to rust --output out"
    Then the exit code is 0
    And the file "out/src/snippet.rs" contains "InvalidDataException"

  Scenario: C# written back says that the class is not the one of .NET
    Given the file "Snippet.cs" with content "public static class Snippet { public static int First(byte[] d) => d.Length > 0 ? d[0] : throw new System.IO.InvalidDataException(\"empty\"); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Caveats of the import: cs-exception-class."

  Scenario: An exception class a host operation may throw is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static void F() { throw new System.IO.FileNotFoundException(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the library exception class FileNotFoundException"
