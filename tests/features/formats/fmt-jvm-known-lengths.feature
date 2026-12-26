@EndToEnd @Layer.jvm
Feature: Known lengths on the JVM
  A store into a JavaScript array appends where the index is the length, and a typed array ignores a store outside. Where
  the length is known, the translation does not ask for it.

  Scenario: A store inside a new list does not ask for the length
    Given the JavaScript module of a block copied into a new Array of 16
    When it is translated to JVM bytecode
    Then "copy" never calls "add"
    And java prints 136 for "copy" of 1

  Scenario: A store at the length still appends
    Given the JavaScript module of a list of 4 stored to up to index 5
    When it is translated to JVM bytecode
    Then "grow" calls "add"
    And java prints 25 for "grow" of 5

  Scenario: A store outside a typed array is still ignored
    Given the JavaScript module of a Uint8Array of 4 stored to up to index 5
    When it is translated to JVM bytecode
    Then java prints 10 for "ignore" of 5
