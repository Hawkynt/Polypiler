@Layer.core
Feature: EndOfStreamException in C# sources
  The module declares the class, as it does InvalidDataException; its base class IOException stays refused (#3934).

  Scenario: A reader that throws it has an exception class of that name
    Given the file "Snippet.cs" with content "public static class Snippet { public static int First(byte[] d) => d.Length > 0 ? d[0] : throw new System.IO.EndOfStreamException(); }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "class EndOfStreamException(Exception):"
    And the file "out/snippet.py" contains "Attempted to read past the end of the stream."

  Scenario: Its base class is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { try { return 6 / n; } catch (System.IO.IOException) { return 1; } } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "the library exception class IOException"
