@Layer.core
Feature: Reference vectors and ULP harness

  # The vectors are the committed files of tests/vectors/float, <function>.<f32|f64>.txt, computed with
  # GNU MPFR and checked against generate/vectors.sha256; tests/vectors/float/generate/crosscheck.py
  # re-derives every record with mpmath at 400 and 800 bits. The harness measures the reference error
  # |(c - lo) / (hi - lo) - frac| of ADR 0005 and compares every special record by its bits.

  Scenario: A correctly rounded implementation measures at most half an ULP
    Given the vector file "sqrt.f64.txt"
    And the implementation "Math.Sqrt" of the .NET runtime
    When the harness measures it
    Then MaxErrorUlp is at most 0.5
    And MisroundedCount is 0

  Scenario: The exact value of a vector lies between its two neighbours
    Given the vector for Exp.f64 with input 1.0
    Then lo is 0x4005BF0A8B145769 and hi is 0x4005BF0A8B14576A
    And frac is less than 0.5

  Scenario: A single-precision result passed off as double precision is caught
    Given the vector file "sin.f64.txt"
    And an implementation that computes sin in f32 and widens the result
    When the harness asserts a bound of 1 ULP
    Then the assertion fails
    And the report names the worst input and an error above 1000000 ULP

  Scenario: A wrong sign of zero is a special-value failure, not a tolerance question
    Given the vector file "sin.f64.txt"
    And an implementation that returns 0.0 for the input -0.0
    When the harness measures it
    Then SpecialFailures contains the input 0x8000000000000000

  Scenario: An edited vector file is refused
    Given the vector file "exp.f64.txt" with one "frac" digit changed
    When the harness loads it
    Then loading fails with "vectors.sha256 mismatch for exp.f64.txt"

  Scenario: An unknown accuracy contract is refused
    Given the operation Sin.f64 with the attribute "accuracy=exactish"
    When its accuracy contract is checked
    Then it reports PLY0262 "Sin.f64: accuracy contract 'exactish' is not available (the contracts are ulp(n) with n > 0, cr and library(<name>))"

  Scenario: A correctly rounded contract is accepted where a correctly rounded implementation is registered
    Given the operation Sin.f64 with the attribute "accuracy=cr"
    When its accuracy contract is checked
    Then it reports nothing
