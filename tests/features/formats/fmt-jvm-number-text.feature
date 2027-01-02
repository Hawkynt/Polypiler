@EndToEnd @Layer.jvm
Feature: Numbers of text on the JVM
  The class library reads and writes the digits, .NET's and ECMA-262's grammars and .NET's layout stand in front
  of it (#4600). The values are .NET's, of the C# compiler's build of the source, and node's.

  Scenario Outline: Numbers read and written as .NET does
    Given the C# functions that read and write numbers
    When they are translated to JVM bytecode for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | jvm/8   |
      | jvm/17  |
      | jvm/21  |

  Scenario: Numbers read by ECMA-262's grammars
    Given the JavaScript fixture "parse.js"
    When it is translated to JVM bytecode for "jvm/21"
    Then every call gives what node gives

  Scenario: Visual Basic's text of a number
    Given the numbers whose text Visual Basic lays out
    When they are translated to JVM bytecode for "jvm/8"
    Then every call gives what the interpreter gives
