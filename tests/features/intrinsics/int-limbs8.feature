@Layer.core
Feature: Integer arithmetic over 8-bit limbs

  # The runtime library of ADR 0301 computes the integers of 32 and 64 bits over limbs of a narrow width
  # (ADR 0303): written once in Polypiler.Core.IR/Helpers/Runtime with the limb width as a parameter,
  # imported into the IR and legalized into by NarrowIntegerLibrary. "The Limbs8 helper" of an operation
  # is that helper at the limb width 8, run in the interpreter on the module legalization made of the
  # operation. The test profile narrow8 is the C# backend of .NET 10 with 8-bit limbs.

  Scenario Outline: u32 operations agree with .NET
    Given the u32 values <a> and <b>
    When the Limbs8 helper for <op> runs
    Then it returns <r>

    Examples:
      | op  | a          | b          | r          |
      | add | 0xFFFFFFFF | 0x00000001 | 0x00000000 |
      | mul | 0x00010001 | 0x00010001 | 0x00020001 |
      | div | 0xFFFFFFFF | 0x00000010 | 0x0FFFFFFF |

  Scenario: Signed division of the minimum by -1 traps
    Given the i32 values -2147483648 and -1
    When the Limbs8 helper for sdiv runs
    Then it raises the IR's overflow trap

  Scenario: Division by zero traps
    Given the u32 values 0x00000005 and 0x00000000
    When the Limbs8 helper for div runs
    Then it raises the IR's division-by-zero trap

  @EndToEnd
  Scenario: The narrow8 profile translates a CRC-32 end to end
    Given the prototype fixture of CRC-32
    When it is translated to C# with the test profile narrow8
    Then the generated code uses only byte arithmetic
    And it computes the fixture's vectors
