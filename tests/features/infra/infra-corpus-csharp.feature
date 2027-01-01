@EndToEnd @Layer.core
Feature: C# corpus entries are held against the original run by dotnet

  Scenario: A translated class gives what the original gives
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.mixer" is checked on "csharp"
    Then every case of "csharp" passes
    And the case with the argument "010203" gave "6"

  Scenario: A translation that differs in one operator fails
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    And the translation has "^" in place of the first "+"
    When the entry "mini.mixer" is checked on "csharp"
    Then "csharp" fails cases, and the first failure names the method, the expected and the given value

  Scenario: A class the frontend refuses is listed with its diagnostic
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.refused" is checked on "csharp"
    Then "csharp" is refused with "PLY1002"

  Scenario: A vector the original does not reproduce stops the entry
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the entry "mini.wrong-vector" is checked on "csharp"
    Then the check fails with "the original gives 6 for Sum(010203), the vector expects 7"
