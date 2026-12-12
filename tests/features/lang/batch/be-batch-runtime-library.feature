@Layer.basic
Feature: Batch integer arithmetic from the IR library

  The dos622 profile of the Batch backend computes its integer arithmetic of 32 and 64 bits with the
  limb library of the IR at a limb width of 4 bits, one digit variable a limb, over the nibble tables
  it declares as its primitives (ADR 0303, #2234). The backend writes none of the arithmetic helpers
  it had.

  @EndToEnd
  Scenario: A 32-bit multiply runs in DOS 6.22
    Given the C# method "public static uint M(uint a, uint b) => a * b;"
    When it is translated to batch dos622 and run in dosbox-x with a = 65537, b = 65537
    Then it prints 131073
    And the script contains no label emitted by EmitMul32

  Scenario: Lines stay within the DOS limit
    Given every Batch backend fixture
    When it is translated to batch dos622
    Then no line of any script is longer than 127 characters
