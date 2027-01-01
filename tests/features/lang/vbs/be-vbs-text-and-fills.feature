@EndToEnd @Layer.core
Feature: Regular expressions, parseInt and fills in VBScript
  The test of a regular expression is a RegExp of the script engine whose pattern writes every set of
  characters out (#3379), parseInt reads the digits of any radix as ECMA-262 does (#3380), and an
  array filled through a view made on the spot is filled in place (#3381), as a part copied out through
  one is copied from the array (#3438).

  Scenario Outline: The test of a regular expression answers as ECMA-262 does
    Given the test of the regular expression "^[0-9A-Fa-f]*$" on its text
    When it is translated to VBScript and run by cscript on <subject>
    Then cscript answers "<answer>"

    Examples:
      | subject       | answer |
      | "09aF"        | yes    |
      | ""            | yes    |
      | "0g"          | no     |
      | "09aF" & vbLf | no     |

  Scenario Outline: parseInt reads the digits of its radix
    Given parseInt with the radix <radix> on its text
    When it is translated to VBScript and run by cscript on <text>
    Then cscript answers "<number>"

    Examples:
      | text     | radix | number |
      | "ff"     | 16    | 255    |
      | " -12px" | 10    | -12    |
      | "0x1F"   | 0     | 31     |

  Scenario: A text without a digit raises an error, as VBScript has no NaN
    Given parseInt with the radix 16 on its text
    When it is translated to VBScript and run by cscript on "zz"
    Then cscript answers "OverflowException"

  Scenario: A function fills the array it is given and returns it
    Given a function that fills its array of 3 with 7 and returns it, and a caller that stores 1 into the result
    When it is translated to VBScript and run by cscript on ""
    Then cscript answers "177"

  Scenario: A part outside the array stores nothing
    Given a fill of 3 elements from index 2 of an array of 4 that returns the array's sum after the error
    When it is translated to VBScript and run by cscript on ""
    Then cscript answers "0"

  Scenario: A part copied out is an array of its own
    Given a function that copies 2 elements from index 1 of the array 1, 2, 3, 4, stores 9 into the copy and returns the digits of both
    When it is translated to VBScript and run by cscript on ""
    Then cscript answers "123493"

  Scenario: A part outside the array is not copied
    Given a function that copies 2 elements from index 3 of an array of 4
    When it is translated to VBScript and run by cscript on ""
    Then cscript answers "ArgumentOutOfRangeException"
