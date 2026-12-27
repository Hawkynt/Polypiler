@EndToEnd @Layer.jvm
Feature: Number text, parseInt and regular-expression tests of JavaScript on the JVM
  The operations every file of the Cipher corpus takes from its framework (#2894): a double as ECMA-262 writes it,
  parseInt and the test of a regular expression, each a static method of the module's class.

  Scenario Outline: A double is written as ECMA-262 writes it
    Given a module that formats a double as ECMA-262 does
    When it is translated to JVM bytecode and run by java on "<value>"
    Then java printed "<text>"

    Examples:
      | value  | text                  |
      | 5E-324 | 5e-324                |
      | 1E-07  | 1e-7                  |
      | 1E+20  | 100000000000000000000 |
      | 1E+21  | 1e+21                 |

  Scenario Outline: parseInt stops at the first character that is no digit
    Given a module that parses an integer of radix <radix> as ECMA-262 does
    When it is translated to JVM bytecode and run by java on "<text>"
    Then java printed "<value>"

    Examples:
      | radix | text  | value |
      | 10    | 12px  | 12.0  |
      | 16    | 0x1fg | 31.0  |
      | 10    | px    | NaN   |

  Scenario Outline: A regular expression sees code units, not code points
    Given a module that tests its text against "^[^]$"
    When it is translated to JVM bytecode and run by java on "<text>"
    Then java printed "<matches>"

    Examples:
      | text         | matches |
      | a            | true    |
      | \uD83D\uDE00 | false   |

  Scenario: A regular expression with too many states is refused
    Given a module that tests its text against "a{5000}"
    When it is checked for the JVM
    Then it is refused with PLY3152 and "a regular expression with too many states"
