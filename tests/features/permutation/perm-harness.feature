@EndToEnd @Layer.js
Feature: BitPerm's own tests run in CI with an audited count

  Scenario: All tests of the pinned page pass under node
    Given the pinned BitPerm page from the corpus
    When I run the test runner as "node tooling/bitperm/run-tests.mjs --page <page> --audit tests/fixtures/bitperm-audit/audit.json"
    Then stdout contains "bitperm tests: 51 passed, 0 failed, 51 total"
    And the exit code is 0

  Scenario: The JSON result lists every test with its section
    Given the pinned BitPerm page from the corpus
    When I run the test runner as "node tooling/bitperm/run-tests.mjs --page <page> --json result.json"
    Then the exit code is 0
    And "result.json" lists 51 tests, all passed, in sections of 6, 4, 3, 2, 5, 4, 2, 5, 6 and 14
    And test 1 of "result.json" is "shl.canRoute: bit 0->4 should be possible" and test 51 is "mul 16-bit: larger patterns"

  Scenario: The audit separates asserting from vacuous tests
    Given "tests/fixtures/bitperm-audit/audit.json"
    Then 48 tests are classified "asserting" or "misnamed"
    And 3 tests are classified "vacuous"
    And the test "mul no collision: 5 * [bits 0,2]" is classified "misnamed"

  Scenario: A failing upstream test fails the job
    Given a copy of the page in which "assertEq(BUILDING_BLOCKS.shl.apply(0x0Fn, 8, 4), 0xF0n)" expects 0xF1n
    When I run the runner on it
    Then stderr contains "✗ shl.apply: mask 0x0F << 4 = 0xF0"
    And the exit code is 1

  Scenario: A changed test count is refused
    Given a copy of the page with the last test removed
    When I run the runner on it
    Then stderr contains "bitperm tests: expected 51 tests, the page defines 50"
    And the exit code is 1

  Scenario Outline: The expected count must be met exactly
    Given the pinned BitPerm page from the corpus
    When I run the test runner as "node tooling/bitperm/run-tests.mjs --page <page> --expect-total <expected>"
    Then the exit code is <exit>

    Examples:
      | expected | exit |
      | 50       | 1    |
      | 51       | 0    |
      | 52       | 1    |

  Scenario: An audit that misses a test fails the job
    Given a copy of the audit without test 12
    When I run the runner on the pinned page with that audit
    Then stderr contains "bitperm audit: test 12 'mul: no collision when bits spread without overlap' is not classified"
    And the exit code is 1

  Scenario: The page as written does not load in standard ECMAScript
    Given the pinned BitPerm page from the corpus
    When I run the test runner as "node tooling/bitperm/run-tests.mjs --page <page> --no-hoist"
    Then stderr contains "ReferenceError: Cannot access 'CPU_MODERN' before initialization"
    And the exit code is 1
