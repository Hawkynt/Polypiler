@Layer.core
Feature: Multiply routing is decided by exact arithmetic
  Where the bits of a multiply's input may land is analysis only; whether a multiply routes bits as a
  mapping claims is decided by the modular product with every carry - by its clean columns, by
  multiplying out every input, or by the SMT solver.

  Scenario: The landing analysis is not the product
    Given the form "(x & 0x03) * 0x03" at 8 bit
    When the landing is analyzed
    Then PossibleMask is 0x07 and CollisionMask is 0x02
    And CarryReachMask is 0x0C and CleanMask is 0xF1
    And the exact evaluation of the form on 0x03 is 0x09

  Scenario Outline: A routing that only the OR model believes is refuted with its carry
    Given the form "<form>" at <width> bit and the claim "<claim>"
    When the routing proof runs
    Then the verdict is Refuted at input <input> with actual value <actual>

    Examples:
      | form                  | width | claim              | input  | actual     |
      | (x & 0x03) * 0x03     | 8     | out0=in0, out2=in1 | 0x03   | 0x09       |
      | (x & 0x03) * 0x03     | 8     | out3=0             | 0x03   | 0x09       |
      | (x & 0x11) * 0x11     | 8     | out0=in0, out5=0   | 0x11   | 0x21       |
      | (x & 0x1111) * 0x1111 | 32    | out14=0            | 0x1111 | 0x01234321 |

  Scenario: A collision-free spread is proved without enumeration
    Given the form "(x & 0x11) * 0x09" at 8 bit and the claim "8:[0,=0,=0,0,4,=0,=0,4]"
    When the routing proof runs
    Then the verdict is Proved with proof class "carry-free-columns"
    And the exact evaluations of 0x00, 0x01, 0x10 and 0x11 are 0x00, 0x09, 0x90 and 0x99

  Scenario: A refuted candidate is reported with its counterexample
    Given the form "(x & 0x03) * 0x03" at 8 bit and the claim "out0=in0, out2=in1"
    When a network using it is offered for verification
    Then the diagnostic is "PLY0813: multiply routing refuted: x=0x03 gives 0x09, the mapping requires 0x05 on mask 0x05"

  Scenario: Every multiply claim BitPerm makes on its test mappings survives exact arithmetic
    Given the claims in "tests/fixtures/permutation/mulfix/bitperm-claims.json"
    When each is put through the routing proof
    Then each verdict is Proved
    And the number of claims checked equals the number in the fixture

  @EndToEnd
  Scenario: The claims are those BitPerm's own multiply block makes
    Given the pinned BitPerm page imported from the corpus
    When its mul.findRoutings runs under node on the 8-bit test route maps of "tests/fixtures/permutation/bitperm-routemaps.json"
    Then it gives 151 claims and they agree with "tests/fixtures/permutation/mulfix/bitperm-claims.json"
