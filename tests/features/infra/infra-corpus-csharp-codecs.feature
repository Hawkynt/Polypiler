@EndToEnd @Layer.core
Feature: C# codecs of the corpus are held against the original run by dotnet

  Scenario: A translated codec gives the bytes of the original and rejects what the original rejects
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.codec" is checked on "csharp"
    Then every case of "csharp" passes
    And the call "Encode 070707" gave "0307"
    And the call "Decode 0307 3" gave "070707"
    And the original and "csharp" both throw on "Decode 03 3"

  Scenario: A translation that accepts what the original rejects fails
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    And the translation has ">" in place of the first "!="
    When the entry "mini.codec" is checked on "csharp"
    Then "csharp" fails the call "Decode(0307, 4)", which the original rejects
