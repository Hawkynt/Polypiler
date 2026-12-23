@Layer.core
Feature: A step through a volatile pointer whose value is used
  A step of *p or p[i] through a volatile pointer whose value is read is a block value (#2047): one volatile
  load into a temporary, one volatile store of the stepped value, and the old value (postfix) or the new one
  (prefix), as ISO C++ [expr.post.incr] and [expr.pre.incr] define it. The index is evaluated once.

  Scenario: The old value is returned
    Given the C++ function "int f(volatile int* p) { return (*p)++; }"
    When it is imported and run on [4]
    Then it returns 4 and the array is [5]
    And the function makes one volatile load and one volatile store
