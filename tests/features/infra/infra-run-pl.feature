@EndToEnd @Layer.pyperl
Feature: Perl toolchain runner

  The Perl runner checks and runs Perl as written on the locked perl, through a driver generated for
  one sub, signature and context; the images it compares are written by hand.

  Scenario: A fixture reproduces its vectors
    Given the Perl module "package Add; sub add { $_[0] + $_[1] } 1;" with the signature "(a: i64 in, b: i64 in) -> i64" in scalar context
    And a vector file with the vectors add(2, 3) = 5 and add(-1, 1) = 0
    When RunVectors is executed with the profile perl/5
    Then the report lists 2 vectors passed and 0 failed
    And the vector "add(2, 3)" has the input image "02000000000000000300000000000000" and the output image "0500000000000000"

  Scenario: One exported function is executed on a list of argument tuples
    Given the fixture "package Div; sub div { use integer; $_[0] / $_[1] } 1;" with the signature "(a: i64 in, b: i64 in) -> i64"
    When ExecuteFunction is called for the export "Div::div" with the tuples (7, 2), (1, 0) and (-7, 2)
    Then the driver prints exactly the lines "0300000000000000", "!divide-by-zero Illegal division by zero" and "fdffffffffffffff"
    And ExecuteFunction returns three results in that order

  Scenario: An integer that became a float is not hidden by the image
    Given the fixture Add.pm with the signature "(a: u64 in, b: u64 in) -> u64"
    When ExecuteFunction is called for the export "Add::add" with the tuples (9223372036854775807, 1) and (18446744073709551615, 1)
    Then the first line is "0000000000000080"
    And the second line starts with "!result-type"

  Scenario: The calling context is the one the signature names
    Given the Perl module "package Ctx; sub ctx { my @r = (4, 5, 6); return @r } 1;"
    When ExecuteFunction is called for "Ctx::ctx" once with the signature "() -> i64" in scalar context and once with "() -> seq<i64>" in list context
    Then the scalar-context line is "0300000000000000"
    And the list-context line is "03000000040000000000000005000000000000000600000000000000"

  Scenario: A wrong expectation is reported, not hidden
    Given the fixture Add.pm and a vector file expecting add(2, 3) = 6
    When RunVectors is executed
    Then the operation fails with the diagnostics PLY0051 and PLY1794 "call 0: expected 6, actual 5"

  Scenario: Code that does not compile is a build failure
    Given the Perl module "package Broken; sub f { my $x = ; } 1;"
    When Compile is executed
    Then the operation fails with the diagnostics PLY0030 and PLY1791 carrying "syntax error"

  Scenario: A program that never returns hits the time limit
    Given the fixture "package Spin; sub spin { 1 while 1 } 1;" and a wall-time limit of 5 seconds
    When ExecuteFunction is called for the export "Spin::spin" with one empty tuple
    Then the operation fails with diagnostic PLY0031
    And no result is returned for any tuple
