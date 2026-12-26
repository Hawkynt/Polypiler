@EndToEnd @Layer.core
Feature: The bits of a floating-point number in VBScript
  VBScript has no cast between a number and its bits. The script takes the exponent and the
  significand apart by exact arithmetic (#3550), which the portable logarithms and powers build on.

  Scenario Outline: The bits of a number are those of .NET
    Given the bits of a number of 64 bits, as two words
    When it is translated to VBScript and run by cscript on <number>
    Then cscript answers "<high> <low>"

    Examples:
      | number | high       | low        |
      | 1.0    | 1072693248 | 0          |
      | -2.5   | 3221487616 | 0          |
      | 0.1    | 1069128089 | 2576980378 |

  Scenario: The bits of a NaN raise an error
    Given the number of the bits 9221120237041090560
    When it is translated to VBScript and run by cscript on 0.0
    Then cscript answers "OverflowException"

  Scenario: A logarithm is the portable one
    Given the binary logarithm of a number
    When it is translated to VBScript and run by cscript on 1024.0
    Then cscript answers "10"
