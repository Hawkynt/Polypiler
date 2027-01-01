@EndToEnd @Layer.pyperl
Feature: Ruby toolchain runner

  The Ruby runner checks and runs Ruby as written on the locked ruby, through a driver generated for
  one method and signature; the images it compares are written by hand.

  Scenario: A fixture reproduces its vectors
    Given the Ruby file "module T; def self.add(a, b) = a + b; end"
    And a vector file for the export "T.add" with the signature "(a: i32 in, b: i32 in) -> i32" and the vectors (2, 3) -> 5 and (-1, 1) -> 0
    When RunVectors is executed with the profile ruby/3.4
    Then the report lists 2 vectors passed and 0 failed
    And the first vector has the input image "0200000003000000" and the output image "05000000"

  Scenario: One exported function is executed on a list of input images
    Given the fixture "module T; def self.div(a, b) = a / b; end" and the signature "(a: i32 in, b: i32 in) -> i32"
    When ExecuteFunction is called for the export "T.div" with the input images of (7, 2), (1, 0) and (-7, 2)
    Then the driver prints exactly the lines "03000000", "!divide-by-zero ZeroDivisionError" and "fcffffff"
    And ExecuteFunction returns three CallOutcomes in that order, the second with the trap class divide-by-zero

  Scenario: An integer beyond 64 bits travels exactly
    Given the fixture "module T; def self.pow2(n) = 2**n; end" and the signature "(n: i32 in) -> bigint"
    When ExecuteFunction is called for the export "T.pow2" with the input image of (64)
    Then the driver prints the line "09000000000000000000000001"

  Scenario: A result of the wrong class is not coerced
    Given the fixture "module T; def self.half(a) = a / 2.0; end" and the signature "(a: i32 in) -> i32"
    When ExecuteFunction is called for the export "T.half" with the input image of (3)
    Then the driver prints the line "!result-type Float"

  Scenario: A wrong expectation is reported, not hidden
    Given the fixture add.rb and the vector file mismatch.vectors.json expecting add(2, 3) = 6
    When RunVectors is executed
    Then the operation fails with the diagnostics PLY0051 and PLY2594 "call 0: expected 6, actual 5"
    And the report lists 0 vectors passed

  Scenario: Code that does not parse is a build failure
    Given the Ruby file "def f(a"
    When Compile is executed
    Then the operation fails with the diagnostics PLY0030 and PLY2591
    And no driver is started

  Scenario: A program that never returns hits the time limit
    Given the fixture spin.rb and a wall-time limit of 5 seconds
    When ExecuteFunction is called for the export "T.spin" with the input image of (1)
    Then the operation fails with diagnostic PLY0031
    And no outcome is returned for any call
