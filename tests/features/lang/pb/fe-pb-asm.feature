@Layer.basic
Feature: PowerBASIC inline assembler lifted to the IR
  The lines of the inline assembler compute on the registers REG sees (#2776), as PB-Compiler's build
  computes them; what reaches the machine itself is refused by name.

  Scenario: The coprocessor is refused by name
    Given the PowerBASIC line "! FLD x#"
    When it is imported
    Then the import fails with PLY1201 naming "FLD"

  Scenario: Port I/O is refused by name
    Given the PowerBASIC line "! OUT DX, AL"
    When it is imported
    Then the import fails with PLY1201 naming "OUT"

  @EndToEnd
  Scenario: The instructions translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/lowlevel/ASMOPS.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals ASMOPS.expected after removing trailing blanks

  @EndToEnd
  Scenario: The string manager's GetStrLoc answers a string's characters and length
    Given the program tests/fixtures/powerbasic/lowlevel/STRLOC.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals STRLOC.expected after removing trailing blanks

  Scenario: A string the string manager hands out is refused by name
    Given the PowerBASIC line "! call GetStrAlloc"
    When it is imported
    Then the import fails with PLY1201 naming "CALL GETSTRALLOC, a handle no variable owns"
