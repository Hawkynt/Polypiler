@EndToEnd @Layer.core
Feature: Statements inside expressions in VBScript
  An assignment used as a value is a statement inside an expression. Where it does not run first in
  its statement, VBScript writes it in the branch that evaluates it, without a closure (#3465).

  Scenario Outline: The statements run where the expression is evaluated, and only then
    Given a JavaScript function of k with the body "<body>"
    When it is translated to VBScript and called with <k> under cscript
    Then cscript answers "<answer>" and the script holds no closure

    Examples:
      | body                                                                                           | k | answer |
      | let x = k; const r = (x * 100 + (x = 7) * 10 + x) \| 0; return r;                              | 2 | 277    |
      | let y = 1; const b = k > 2 && (y = (k * 2) \| 0) > 7; return b ? y : -y;                       | 1 | -1     |
      | let y = 1; const b = k > 2 && (y = (k * 2) \| 0) > 7; return b ? y : -y;                       | 4 | 8      |
      | let n = k, s = 0, c = 0; while ((c = n--) > 0) s = (s * 3 + c) \| 0; return (s * 10 + c) \| 0; | 4 | 1420   |

  Scenario Outline: Statements that await run after the operand before them
    Given an async function of x that returns x plus an awaited assignment of ten times x to x
    When it is translated to VBScript and its task for <x> is awaited under cscript
    Then cscript answers "<answer>" and the script holds no closure

    Examples:
      | x | answer |
      | 2 | 22     |
      | 0 | 0      |

  Scenario: Statements that await in a branch stay refused
    Given an async function that awaits in statements of a branch
    When it is translated to VBScript
    Then the translation is refused with PLY0102
