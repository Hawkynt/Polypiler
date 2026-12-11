@Layer.basic
Feature: Emit a Perl process status as an 8086 DOS COM program

  The declared status of a parameterless Perl function under an explicit i32 contract is emitted as the
  five bytes MOV AX,4Cxxh and INT 21h of a DOS COM program (#1652). NASM assembles the same bytes from
  tests/fixtures/retro/x86-16/exit-emit/EXIT.ASM, the typed 8086 decoder reads them back, and DOS ends
  the process with the status.

  @EndToEnd
  Scenario: Execute and read back the emitted artifact
    Given the Perl function Run that returns 42 under the explicit i32 contract
    When its IR is emitted as a DOS COM process
    Then the artifact matches the NASM reference and the decoder reads its exit routine
    And a native DOS process exits with status 42

  Scenario: Refuse a result that cannot be a DOS status
    Given the same entry returns 256
    When its IR is emitted as a DOS COM process
    Then emission reports "PLY3648" and creates no artifact
