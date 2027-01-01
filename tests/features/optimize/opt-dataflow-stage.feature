@EndToEnd @Layer.core
Feature: The DataFlow stage

  Between the rules and legalization, every function some DIR pass wants is converted to DIR, the
  passes run, and a function a pass changed is structured back (#2212). The loop of the scenarios is
  Count(n) of the steps: it carries s, which nothing reads after its update, next to the counter i.

  Scenario: A dead block parameter is removed
    Given a C# loop carrying a local that is never read after its update
    When it is translated with --opt default --explain-opt
    Then the remarks list "O0603" as applied
    And the output returns the same values as with --opt none

  Scenario: A function no pass wants keeps its tree
    Given a function without loops
    When the DataFlow stage runs
    Then its IR text is identical before and after the stage

  Scenario: The stage can be switched off
    Given the same loop
    When it is translated with --disable-opt O0603
    Then no DataFlow conversion happens for it
