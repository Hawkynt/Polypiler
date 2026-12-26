@Layer.visualbasic
Feature: A conditional with statements in a branch in Visual Basic
  A conditional that is the whole value of its statement and has a statement in a branch is an If with
  the statement in each branch (#3300). Inside a larger expression it is the call of a lambda, which
  Visual Basic has from version 10 on.

  Scenario: A getter that copies an array is an If
    Given the JavaScript getter "get key() { return this._key ? (this.reads++, [...this._key]) : null; }"
    When it is translated to "vbnet/vb16.9"
    Then the file contains no "Function()"
    And a change of the array it returns does not change the key

  Scenario: Only the branch chosen runs
    Given the JavaScript function "let k = 0; const v = n > 2 ? (k += 1, k * 2) : (k += 10, k * 3); return v * 100 + k;"
    When it is translated to "vbnet/vb16.9"
    Then called with 2 it returns 3010
    And called with 3 it returns 201

  Scenario: A conditional inside a larger expression is refused where there is no lambda
    Given the JavaScript function "let k = n; return 1 + n * (n > 2 ? (k += 1, k) : k);"
    When it is translated to "vbnet/vb9"
    Then the translation is refused with PLY0102
