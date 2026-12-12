@Layer.core
Feature: SSA construction from the tree
  TreeToDir converts a function of the tree into DIR: structured statements become blocks, a local the
  function changes becomes SSA values with block parameters (Braun et al.), a local whose address is taken
  stays in memory, and a function with a construct DIR has no operation for stays a tree with PLY4107.

  Scenario: A counted loop gets one block parameter per changed local
    Given the C# method "static int S(int n) { int s = 0; for (int i = 0; i < n; i++) s += i; return s; }"
    When it is converted to DIR
    Then the loop header block has exactly the parameters i and s
    And DirInterpreter returns 45 for n = 10

  Scenario: An address-taken local stays in memory
    Given the C# method "static unsafe int A() { int x = 1; int* p = &x; *p = 2; return x; }"
    When it is converted to DIR
    Then x is accessed by load and store
    And DirInterpreter returns 2

  Scenario: A construct without a DIR form is left alone
    Given a function containing an await
    When it is converted to DIR
    Then PLY4107 is reported naming "await"
    And the function is unchanged
