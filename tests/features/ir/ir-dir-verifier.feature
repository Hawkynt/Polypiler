@Layer.native
Feature: The DIR verifier
  DirVerifier checks a DIR function against the invariants of ADR 0100 (#130): types as the tree verifier
  has them, dominance, block-parameter arity and terminator structure, plus the rules operation families
  register. LLVM's verifier is the independent oracle: every fixture has an LLVM IR twin with phis for
  block parameters, which opt accepts exactly when DirVerifier does.

  @ExternalInterop
  Scenario: A loop with block parameters is valid
    Given the DIR text of the function "sum" from tests/fixtures/dataflow/verifier/valid/sum.dir
    When it is verified
    Then no diagnostic is reported
    And opt -passes=verify accepts sum.ll

  Scenario: A use that its definition does not dominate is refused
    Given the DIR text
      """
      fn f(c: bool) -> i32 {
      entry: branch c, a(), b()
      a():
        x = add.i32 1, 2
        jump b()
      b(): return x
      }
      """
    When it is verified
    Then PLY4101 is reported: "DIR 'f': use of x in block b is not dominated by its definition"

  Scenario: An edge with the wrong number of arguments is refused
    Given the DIR text
      """
      fn f() -> i32 {
      entry: jump exit(1, 2:i32)
      exit(r: i32): return r
      }
      """
    When it is verified
    Then PLY4102 is reported for edge 0 of block entry: 2 arguments, 1 parameter

  Scenario: A rule registered for an operation runs on it
    Given a rule "no-divide" registered for "div.i32" that reports PLY4100 on every use
    And the DIR text of a function with one "div.i32"
    When it is verified
    Then exactly one PLY4100 names the rule's instruction
