@Layer.core
Feature: The target execution guide
  Scenario: The guide lists the decisions and is indexed
    Given docs/architecture/TARGET-EXECUTION.md
    When its headings are read
    Then it has the headings "Integer representation", "Storage", "Invocation", "Exceptions", "Parallelism" and "Memory access"
    And DocumentationChecks.LinkErrors returns no missing target for it and docs/README.md

  Scenario: A missing decision is caught
    Given a fixture copy without "Invocation"
    When its headings are read
    Then the check names "Invocation"

  Scenario: A dangling link is caught
    Given a fixture copy linking "../adr/0399-missing.md"
    When its links are checked
    Then the finding names "../adr/0399-missing.md"

  Scenario: The worked example describes COMMAND.COM as a virtual architecture
    Given docs/architecture/TARGET-EXECUTION.md
    When the section "Worked example: MS-DOS 6.22 COMMAND.COM" is read
    Then it states the primitives "SET", "IF", "GOTO", "CALL" and "FOR"
    And it states the storage as environment variables within the environment space
    And it states the limit of 127 characters per line
