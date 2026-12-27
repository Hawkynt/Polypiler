@Layer.core
Feature: Structuring DIR into the tree
  DirToTree structures a DIR function into the tree that every backend prints: a reducible graph into
  loops, blocks, ifs and switches with break and continue (Ramsey, "Beyond Relooper"), an irreducible one,
  or one over the size budget, into a dispatch loop with PLY4103. Block parameters become locals, copied
  in parallel on every edge.

  Scenario: A reducible loop becomes a while loop
    Given the DIR function sum of the core feature
    When it is structured
    Then the tree holds one IrWhile and no IrSwitch
    And IrInterpreter returns 45 for n = 10

  Scenario: An irreducible loop becomes a dispatch loop
    Given the DIR function with blocks entry -> A, entry -> B, A -> B, B -> A, A -> exit
    When it is structured
    Then the tree holds one IrWhile(true) with an IrSwitch over a label local
    And PLY4103 is reported for the function
    And IrInterpreter agrees with DirInterpreter on the inputs 0, 1 and 2

  Scenario: Swapped block arguments are copied in parallel
    Given a loop that jumps to header(b, a) from header(a: i32, b: i32)
    When it is structured and run for 3 iterations from a = 1, b = 2
    Then it returns a = 2 and b = 1
