@Layer.core
Feature: Capability matrix browser

  @EndToEnd
  Scenario: The report is rendered as a source-by-target grid
    Given the report "four-languages" with the languages csharp, javascript, kotlin and perl
    And csharp/net10 to javascript/es2022 at "verified" and javascript/es2022 to csharp/net10 at "compiled"
    When I run "report capability-matrix --report four-languages.capabilities.json --out index.html"
    Then the exit code is 0
    And "index.html" is well-formed and every fragment link resolves
    And the grid has 4 rows and 4 columns of data cells
    And the cell in row "csharp", column "javascript" reads "verified"
    And the cell in row "javascript", column "csharp" reads "compiled"
    And the legend counts 1 "verified", 1 "compiled" and 14 "planned" cells

  Scenario: A planned pair is shown as planned and claims no evidence
    Given the report "four-languages"
    When the page is generated
    Then the cell in row "kotlin", column "perl" reads "planned"
    And it links to "#pair.planned"
    And the page contains no detail section "pair.kotlin.perl"

  Scenario: Differing profile pairs are marked and listed
    Given the report "two-profiles" where csharp/net10 to javascript/es5 is at "emitted"
    When the page is generated
    Then the cell in row "csharp", column "javascript" reads "verified*"
    And the detail section "pair.csharp.javascript" has 2 rows with the states "verified" and "emitted"

  @EndToEnd
  Scenario: An unbacked claim is not rendered
    Given the report "unbacked" claiming kotlin to perl at "verified" without evidence
    When I run "report capability-matrix --report unbacked.capabilities.json --out index.html"
    Then the exit code is 1
    And stderr contains "PLY0061"
    And the file "index.html" does not exist

  @EndToEnd
  Scenario: A stale page fails the check
    Given "index.html" generated from "four-languages"
    When I run "report capability-matrix --report two-profiles.capabilities.json --out index.html --check"
    Then the exit code is 1
    And stderr contains "PLY0091: generated document out of date: 'index.html' differs"
    And "index.html" is unchanged

  Scenario: The page needs neither script nor network
    Given the report "four-languages"
    When the page is generated twice
    Then both pages are byte-identical
    And the page contains no "script" element and no "http" reference outside evidence links
