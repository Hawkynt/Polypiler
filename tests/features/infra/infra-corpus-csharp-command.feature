@EndToEnd @Layer.core
Feature: The C# corpus is checked from the command line

  Scenario: An entry is checked and reported
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When I check the C# corpus with "mini.mixer --targets csharp --require csharp --report report.md"
    Then the command exits with 0
    And the report has the row of "mini.mixer" with "357 / 357 pass"

  Scenario: A repository without entries is refused
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When I check the C# corpus with "--repository mini/other --targets csharp"
    Then the command exits with 1
    And the error names "PLY0026" and "no entry comes from the repository 'mini/other'"
