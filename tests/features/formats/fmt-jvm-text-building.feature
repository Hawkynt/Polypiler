@EndToEnd @Layer.jvm
Feature: Text built by count, from code units and in a radix on the JVM
  The operations that build text (#2927): repetition, padding, and the digits of an integer in a radix, as node
  has them.

  Scenario Outline: A text is padded in front as padStart does
    Given a module that pads its text in front to <length> with "<filler>"
    When it is translated to JVM bytecode and run by java on "<text>"
    Then java printed "<padded>"

    Examples:
      | text | length | filler | padded     |
      | abc  | 10     | xyz    | xyzxyzxabc |
      | abc  | 3      | 0      | abc        |

  Scenario Outline: An integer is written in a radix as toString does
    Given a module that writes an integer in radix <radix> with sign and magnitude
    When it is translated to JVM bytecode and run by java on "<value>"
    Then java printed "<text>"

    Examples:
      | value       | radix | text      |
      | -2147483648 | 16    | -80000000 |
      | 2147483647  | 36    | zik0zj    |

  Scenario: A negative count traps
    Given a module that repeats "ab" as often as its argument says
    When it is translated to JVM bytecode and run by java on "-1"
    Then java printed "ArithmeticException"

  Scenario Outline: A double is written with fixed digits as toFixed does
    Given a module that writes a double with two fixed digits
    When it is translated to JVM bytecode and run by java on "<value>"
    Then java printed "<text>"

    Examples:
      | value  | text  |
      | 0.125  | 0.13  |
      | 1.005  | 1.00  |
      | -0.001 | -0.00 |
      | 1e21   | 1e+21 |

  Scenario: The fixed digits of .NET stay refused
    Given a module that writes a double with two fixed digits as .NET does
    When it is checked for the JVM
    Then it is refused with PLY3152 and "intrinsic 'FixedDotNet'"
