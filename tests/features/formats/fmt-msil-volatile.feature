@Layer.core
Feature: Volatile accesses in MSIL
  The volatile. prefix of ECMA-335 §III.2.6 applies to ldind and stind, never to ldelem and stelem, so a load or
  store through a volatile view (#2050) reaches its element through ldelema after the view's bounds check.

  Scenario: A polling loop keeps its load
    Given the C++ function "int poll(volatile int* status) { int n = 0; while ((*status & 1) == 0) { n++; } return n; }"
    When it is translated to MSIL
    Then the loop holds a volatile. ldind.i4
    And ILVerify reports nothing
