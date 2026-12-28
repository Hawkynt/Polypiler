@EndToEnd @Layer.core
Feature: Integers past 2^53 in VBScript
  A BigInt (#3499) and an integer of 64 bits (#3504) are a number up to 2^53 - 1 and limbs of 24 bits
  beyond it, so no operation loses a bit.

  Scenario Outline: A script over BigInt gives what node gives
    Given the JavaScript function "<function>"
    When it is translated to VBScript and run by cscript on <arguments>
    Then cscript answers "<answer>"

    Examples:
      | function | arguments                | answer               |
      | modPow   | "2", "10", "1000"        | 24                   |
      | modPow   | "3", "200", "1000000007" | 136318165            |
      | square   | "18446744073709551615"   | 1                    |
      | square   | "4294967295"             | 18446744065119617025 |

  Scenario Outline: An operation on 64 bits keeps the bits of its type
    Given the C# function "<function>"
    When it is translated to VBScript and run by cscript on <arguments>
    Then cscript answers "<answer>"

    Examples:
      | function | arguments                  | answer                |
      | Triple   | "6148914691236517205"      | 0                     |
      | Triple   | "9007199254740993"         | 27021597764222980     |
      | Sum      | "9223372036854775807", "1" | OverflowException     |
      | Quotient | "1", "0"                   | DivideByZeroException |
