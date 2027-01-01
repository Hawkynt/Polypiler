@EndToEnd @Layer.core
Feature: C# codecs of the corpus are held against the original run by dotnet

  Scenario: A translated codec gives the bytes of the original and rejects what the original rejects
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.codec" is checked on "csharp"
    Then every case of "csharp" passes
    And the call "Encode 070707" gave "0307"
    And the call "Decode 0307 3" gave "070707"
    And the original and "csharp" both throw on "Decode 03 3"

  Scenario: A codec with a parameter of its own and a second class gives the bytes of the original
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.marked" is checked on "csharp"
    Then every case of "csharp" passes
    And the call "Pack 0707070707 0" gave "000507"
    And the call "Unpack 000507 0 5" gave "0707070707"
    And the original and "csharp" both throw on "Unpack ff01 255 1"

  Scenario: An adapter calls an overload, an object and a stream of the original
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.adapted" is checked on "csharp"
    Then every case of "csharp" passes
    And the call "Encode 050709" gave "05020215"
    And the call "Decode 05020215" gave "050709"
    And the original and "csharp" both throw on "Decode 04"

  Scenario: A decoder is checked with streams of an encoder that is not translated
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.decoder" is checked on "csharp"
    Then every case of "csharp" passes
    And the call "Decode 05020215" gave "050709"
    And the original and "csharp" both throw on "Decode 04"

  Scenario: A translation that accepts what the original rejects fails
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    And the translation has ">" in place of the first "!="
    When the entry "mini.codec" is checked on "csharp"
    Then "csharp" fails the call "Decode(0307, 4)", which the original rejects
