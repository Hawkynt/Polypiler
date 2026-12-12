@Layer.core
Feature: DIR functions
  A function of the data-flow IR (DIR, ADR 0015) is blocks of SSA values with block parameters in place
  of phis and a terminator ending every block (ADR 0100). DirText prints and parses it exactly; DirFormat
  writes it as versioned bytes and reads it back.

  Scenario: A loop with a block parameter round-trips through text
    Given the DIR text
      """
      fn sum(n: i32) -> i32 {
      entry: jump loop(0, 0)
      loop(i: i32, s: i32):
        c = lt.i32 i, n
        branch c, body(), exit(s)
      body():
        s2 = add.i32 s, i
        i2 = add.i32 i, 1
        jump loop(i2, s2)
      exit(r: i32): return r
      }
      """
    When it is parsed and printed
    Then the printed text equals the input

  Scenario: An unresolved indirect jump is representable
    Given a DIR block ending in "indirect_jump t -> unresolved"
    When the function is serialized with IrModuleFormat and read back
    Then the terminator is IndirectJump with no known targets

  Scenario: Unparsable text is refused
    Given the DIR text "fn f() { entry: jump nowhere( }"
    When it is parsed
    Then PLY4106 is reported for line 1
