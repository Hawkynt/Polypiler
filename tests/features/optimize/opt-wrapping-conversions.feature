@Layer.core
Feature: O0062 computes a big integer a conversion cuts in a fixed width
  A conversion that wraps to at most 64 bits asks for the low bits of its operand, as a mask does. A sum of
  two words is then the sum of the target, not one of integers of any size.

  Scenario: A masked sum of 64-bit words is native arithmetic
    Given the JavaScript function splitmix that masks each step with 0xFFFFFFFFFFFFFFFFn
    When it is imported and O0062 runs
    Then no operation of the function has the type bigint
    And splitmix of 1000 is 13642583720730662173, the value node 22 gives

  Scenario: A conversion that traps keeps the exact product
    Given a module that converts a * b to u64 and traps where it does not fit
    When O0062 runs
    Then the product still has the type bigint
    And 4294967296 times 4294967296 traps with "integer overflow"
