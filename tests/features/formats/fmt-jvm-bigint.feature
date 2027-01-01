@EndToEnd @Layer.jvm
Feature: Arbitrary-precision integers on the JVM
  The IR's bigint, a JavaScript BigInt nothing bounds, is java.math.BigInteger (#2919): exact at any magnitude,
  a trap where the IR traps.

  Scenario Outline: An operation is exact at any magnitude
    Given a module that computes "<operation>" of two arbitrary-precision integers
    When it is translated to JVM bytecode and run by java on "<a>" and "<b>"
    Then java printed "<result>"

    Examples:
      | operation | a                    | b                    | result                                  |
      | Multiply  | 18446744073709551615 | 18446744073709551615 | 340282366920938463426481119284349108225 |
      | Divide    | -7                   | 2                    | -3                                      |
      | Remainder | -7                   | 2                    | -1                                      |
      | And       | -1                   | 255                  | 255                                     |

  Scenario: A zero divisor traps
    Given a module that computes "Divide" of two arbitrary-precision integers
    When it is translated to JVM bytecode and run by java on "5" and "0"
    Then java printed "java.lang.ArithmeticException"

  Scenario Outline: An unsigned word becomes the number of its bits
    Given a module that makes an arbitrary-precision integer of an unsigned 64-bit word
    When it is translated to JVM bytecode and run by java on the bits "<bits>"
    Then java printed "<result>"

    Examples:
      | bits             | result               |
      | 0                | 0                    |
      | 7fffffffffffffff | 9223372036854775807  |
      | 8000000000000000 | 9223372036854775808  |
      | 80ff00fe01fd02fc | 9295149246871044860  |
      | ffffffffffffffff | 18446744073709551615 |

  Scenario: The conversion of a word needs no constant
    Given a module that makes an arbitrary-precision integer of an unsigned 64-bit word
    When it is translated to JVM bytecode
    Then the class does not contain "18446744073709551616"

  Scenario: A value of the dynamic type is still refused
    Given a module with a parameter of the dynamic type
    When it is checked for the JVM
    Then it is refused with PLY3151
