@EndToEnd @Layer.jvm
Feature: ToInt32 and ToUint32 of ECMA-262 on the JVM

  Scenario Outline: The word of a number is that of node
    Given the JavaScript function "function word(a, b) { return (a * b) >>> 0; }" of two numbers
    When it is translated to JVM bytecode and run by java with <a> and <b>
    Then java prints <word>

    Examples:
      | a          | b          | word       |
      | 65537      | 65537      | 131073     |
      | -1.5       | 1          | 4294967295 |
      | 4294967295 | 4294967295 | 0          |

  Scenario: A number without a word is 0, not an exception
    Given the JavaScript function "function word(a, b) { return (a * b) >>> 0; }" of two numbers
    When it is translated to JVM bytecode and run by java with 1e308 and 1e308
    Then java prints 0
    And the class has 1 "drem" and 1 call of "$to_int32"
