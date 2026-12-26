@EndToEnd @Layer.jvm
Feature: C# corpus entries translated to the JVM are held against the original run by dotnet

  Scenario Outline: A translated class gives what the original gives
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "<entry>" is checked on "jvm"
    Then every case of "jvm" passes
    And the call "<call>" gave "<result>"

    Examples:
      | entry      | call          | result |
      | mini.mixer | Sum 010203    | 6      |
      | mini.codec | Encode 070707 | 0307   |

  Scenario: The original and the translation reject the same stream
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.codec" is checked on "jvm"
    Then the original and "jvm" both throw on "Decode 03 3"

  Scenario: A translation that accepts what the original rejects fails
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    And the translation has ">" in place of the first "!="
    When the entry "mini.codec" is checked on "jvm"
    Then "jvm" fails the call "Decode(0307, 4)", which the original rejects
