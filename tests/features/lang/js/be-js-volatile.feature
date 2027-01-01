@Layer.core
Feature: Volatile accesses in JavaScript
  A load or store through a volatile view of an integer element type (#2051) is Atomics.load or Atomics.store
  (ECMA-262 §25.4), which an engine never merges or hoists, from ES2017 on, after the bounds check of a plain
  access. The helper $astore makes the store.

  Scenario: Two equal stores both stay
    Given the C++ function "void send(volatile unsigned char* reg) { *reg = 4; *reg = 4; }"
    When it is translated to JavaScript ES2017
    Then the function calls Atomics.store twice
