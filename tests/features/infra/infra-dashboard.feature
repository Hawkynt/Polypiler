@Layer.core
Feature: Compatibility dashboard built from CI results

  @EndToEnd
  Scenario: A pair verified on every leg is shown as verified
    Given the run tree "all-verified" with legs "linux-x64" and "windows-x64" at commit "1111111111111111111111111111111111111111"
    And both legs hold a gate record with state "verified" for the pair javascript to csharp, profiles "node-es2022" and "net9"
    When I run "report dashboard --runs all-verified --commit 1111111111111111111111111111111111111111 --capabilities capabilities.json --out out"
    Then the exit code is 0
    And "out/dashboard.json" lists that pair with summary "verified" and cells "linux-x64": "verified", "windows-x64": "verified"
    And "out/index.html" is well-formed and contains a row with the text "javascript", "csharp" and "verified"

  Scenario: The summary is the lowest state among the legs that ran the pair
    Given the run tree "mixed" where the pair powerbasic to csharp is "verified" on "linux-x64" and "compiled" on "windows-x64"
    And the pair csharp to rust has a record with state "executed" on "linux-x64" only
    When the dashboard is generated for the tree's commit
    Then the pair powerbasic to csharp has summary "compiled"
    And the pair csharp to rust has summary "executed" and cell "windows-x64": "not run"

  Scenario: A declared pair without any record is planned, not omitted
    Given the run tree "mixed" and a capability report declaring the pair kotlin to perl
    When the dashboard is generated for the tree's commit
    Then the pair kotlin to perl is listed with summary "planned" and both cells "not run"

  @EndToEnd
  Scenario: Evidence from another commit is refused
    Given the run tree "stale" whose "windows-x64" run.json names commit "2222222222222222222222222222222222222222"
    When I run "report dashboard --runs stale --commit 1111111111111111111111111111111111111111 --capabilities capabilities.json --out out"
    Then the exit code is 1
    And stderr contains "PLY0090: dashboard evidence missing or stale: leg 'windows-x64' ran commit 2222222222222222222222222222222222222222"
    And the directory "out" contains no file

  Scenario: A gate record whose evidence does not match is not shown
    Given the run tree "tampered" where one evidence file was altered after its hash was recorded
    When the dashboard is generated for the tree's commit
    Then the exit code is 1
    And stderr contains "PLY0058"
    And the directory "out" contains no file

  Scenario: Generation is deterministic and reads no clock
    Given the run tree "all-verified"
    When the dashboard is generated twice, one hour apart
    Then "dashboard.json" and "index.html" are byte-identical between the two outputs
