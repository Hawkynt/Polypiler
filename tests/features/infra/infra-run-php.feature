@EndToEnd @Layer.pyperl
Feature: PHP toolchain runner

  The PHP runner lints and runs PHP as written on the locked php, started without any ini file and
  with one fixed configuration, through a driver generated for one function and signature; the
  images it compares are written by hand.

  Scenario: One exported function is executed once per input image
    Given the file mod.php containing "function f(int $a, int $b): int { return $a % $b; }"
    And the signature (a: i64, b: i64) -> i64
    When ExecuteFunction is called for the export "f" with the input images of (-7, 3), (7, -3) and (1, 0)
    Then the driver prints exactly the lines "ffffffffffffffff", "0100000000000000" and "!divide-by-zero DivisionByZeroError"
    And ExecuteFunction returns two output images and one outcome with the trap class divide-by-zero, in that order
    And the input image of the first call is "f9ffffffffffffff0300000000000000"

  Scenario: Integer overflow comes back as the float alternative of a union
    Given the file overflow.php containing "function g(int $a): int|float { return $a + 1; }"
    And the signature (a: i64) -> union<i64|f64>
    When ExecuteFunction is called for the export "g" with the input images of (9223372036854775807) and (1)
    Then the driver prints exactly the lines "01000000000000e043" and "000200000000000000"

  Scenario: Byte strings and by-reference parameters survive the round trip
    Given the file bytes.php containing "function h(string $s): string { return strrev($s); }" and "function inc(int &$x): void { $x++; }"
    When Record is executed for h with the input image "0300000000ff80" and for inc with the signature (x: i64 inout) -> void and the input image "2900000000000000"
    Then the recorded output image of h is "0300000080ff00"
    And the recorded output image of inc is "2a00000000000000"

  Scenario: A wrong expectation is reported, not hidden
    Given mod.php and the vector file mismatch.vectors.json expecting f(-7, 3) = 2
    When RunVectors is executed
    Then the operation fails with the diagnostics PLY0051 and PLY2494 "call 0: expected 2, actual -1"
    And the report lists 0 vectors passed

  Scenario: A syntax error is a build failure
    Given the file syntax-error.php containing "<?php function f( { }"
    When Compile is executed
    Then the operation fails with the diagnostics PLY0030 and PLY2491
    And the run outcome is BuildFailed and no driver process was started

  Scenario: A function that never returns hits the time limit
    Given the file spin.php containing "function s(): int { while (true) {} }"
    And a wall-time limit of 2 seconds
    When ExecuteFunction is called for the export "s" with one empty input image
    Then the operation fails with diagnostic PLY0031
    And no outcome is returned for any call

  Scenario: A failing PHPUnit suite is reported, not hidden
    Given the package sample-package with two tests of which one fails
    When RunTests is executed
    Then the TestReport has Total 2, Passed 1 and Failed 1 and the operation carries diagnostic PLY2498 "1 of 2 tests failed"
    And no network connection was attempted during composer install
