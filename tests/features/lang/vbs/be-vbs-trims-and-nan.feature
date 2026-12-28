@EndToEnd @Layer.core
Feature: White space and NaN in VBScript
  A trim takes off the white space of ECMA-262 or of .NET, as the operation names it (#3388). VBScript
  has no NaN, so a script stops where it would need one instead of going on with 0 (#3389).

  Scenario Outline: A trim takes off the white space of its set
    Given the trim of the <set> white space
    When it is translated to VBScript and run by cscript on <text>
    Then cscript answers "<answer>"

    Examples:
      | set    | text                             | answer |
      | Ecma   | ChrW(65279) & "a" & ChrW(12288)  | 1      |
      | Ecma   | ChrW(133) & "a"                  | 2      |
      | DotNet | ChrW(133) & "a" & ChrW(8195)     | 1      |
      | DotNet | ChrW(65279) & "a"                | 2      |

  Scenario Outline: A NaN raises an error where it is reached
    Given a function that returns NaN for an empty text and 1 for another
    When it is translated to VBScript and run by cscript on <text>
    Then cscript answers "<answer>"

    Examples:
      | text | answer            |
      | "a"  | 1                 |
      | ""   | OverflowException |

  Scenario: A NaN in a constant table is refused
    Given a constant table that holds a NaN
    When it is checked for VBScript
    Then it is refused with "PLY2650"
