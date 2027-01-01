@Layer.core
Feature: The README is true

  What the README says works is generated from the reports, and its quick start runs as printed (#4576).

  @EndToEnd
  Scenario: The quick start works as printed
    Given an empty folder with "Adler32.cs", the source the quick start links
    When the commands of the section "Quick start" run there
    Then each has exit code 0
    And "generated/adler32.go" is the Go code the section shows

  Scenario Outline: A claim without evidence is caught
    Given a copy of the README and its sources
    And <claim>
    When the documentation is checked
    Then the exit code is not 0
    And the check names "<problem>"

    Examples:
      | claim                                                    | problem                                                                          |
      | the status shows csharp to go as "verified"              | csharp -> go is shown as 'verified' but the capability report gives 'planned'    |
      | the status shows one more algorithm from csharp to rust  | passing algorithms of 'CompressionWorkbench' but its report counts               |
      | the matrix shows the backend of TypeScript as "✅"        | TypeScript is shown with ✅ but 'docs/support/typescript.md' says 'writes: planned' |

  Scenario: A README behind its sources passes until the refresh
    Given a copy of the README and its sources
    And the status shows no corpus from csharp to go
    When the documentation is checked
    Then the check passes

  Scenario: A pair at the lowest state is shown as planned
    Given a copy of the README and its sources
    When the README is generated
    Then the status shows visualbasic to csharp as "planned"
