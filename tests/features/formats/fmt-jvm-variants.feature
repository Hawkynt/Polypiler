@EndToEnd @Layer.jvm
Feature: Values of a kind known at run time on the JVM
  A value whose kind is known only when the program runs is an Object: the box of its number, its text, its array,
  null for the one nothing was given to, and an object of the module's class for the kinds Java has no type of (#4881).

  Scenario Outline: Values <values>
    Given the module of values <values>
    When it is translated to JVM bytecode for "<profile>"
    Then every call gives what the interpreter gives

    Examples:
      | values                                | profile |
      | of every kind                         | jvm/8   |
      | of every kind                         | jvm/21  |
      | in every place                        | jvm/8   |
      | in every place                        | jvm/21  |
      | that hold one container or object     | jvm/17  |
      | that hold objects of a hierarchy      | jvm/21  |
      | whose text may be missing             | jvm/21  |

  Scenario: A number or a text of JavaScript
    Given the JavaScript source "export function f(n) { let x = n; if (n > 1) x = 'a' + n; return typeof x + x; }"
    When it is translated to JVM bytecode for "jvm/21"
    Then f of 1 is "number1"
    And f of 2 is "stringa2"

  Scenario: Visual Basic's operators over its variants
    Given the Visual Basic fixture "Variants"
    When it is translated to JVM bytecode for "jvm/21"
    Then every expression gives the documented value

  Scenario: A payload of another kind is refused
    Given the module of values in every place
    When it is translated to JVM bytecode for "jvm/21"
    Then the call of MadeAsAnother throws "java.lang.ClassCastException"
