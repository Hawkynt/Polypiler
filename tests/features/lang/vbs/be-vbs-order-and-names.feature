@EndToEnd @Layer.core
Feature: Evaluation order and names in VBScript
  An operand runs once and before the operands to its right (#3396), and names that differ by case
  alone, which VBScript takes for one, stay apart (#3387).

  Scenario Outline: An operand runs once, before the ones to its right
    Given a C# function with the body "<body>" beside a Next that counts its calls and gives 0
    When it is translated to VBScript and run by cscript
    Then cscript answers "<answer>"

    Examples:
      | body                                                               | answer |
      | var a = new int[4]; a[Next()] = 1; return a[0] * 10 + Calls;       | 11     |
      | var a = new int[4]; a[Next()] += 2; return a[0] * 10 + Calls;      | 21     |
      | var i = 1; return Two(i, ++i);                                     | 12     |
      | Calls = 3; return Two(Calls, Next());                              | 30     |

  Scenario: A store outside the array stores nothing, and its value has run
    Given a C# function with the body "var a = new int[2]; try { a[2] = Next(); } catch (Exception) { return 100 + Calls + a[0] + a[1]; } return 0;" beside a Next that counts its calls and gives 0
    When it is translated to VBScript and run by cscript
    Then cscript answers "101"

  Scenario: A field and an inherited method whose names differ by case alone
    Given a JavaScript class with the field "result" that overrides the method "Result" of its base class
    When it is translated to VBScript and run by cscript
    Then cscript answers "13"

  Scenario: A local and a constant whose names differ by case alone
    Given a JavaScript function that copies the constant LIMIT of 9 into its local limit and returns limit + 1
    When it is translated to VBScript and run by cscript
    Then cscript answers "10"
