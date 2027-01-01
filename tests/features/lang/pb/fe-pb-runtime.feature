@Layer.basic
Feature: PowerBASIC run-time functions
  RND is PowerBASIC's own generator (#2357), so a seeded program draws the numbers PB-Compiler's build
  draws. The screen of a PowerBASIC program is the text it writes: CLS and LOCATE move the cursor POS and
  CSRLIN read, COLOR, WIDTH and PALETTE do nothing, and SCREEN's graphics are refused.

  Scenario: A seeded random sequence is the DOS build's
    Given the PowerBASIC line "RANDOMIZE 7 : PRINT INT(RND * 100); INT(RND * 100)"
    When it is imported and run
    Then it prints " 59  29"

  @EndToEnd
  Scenario: A seeded program translated to C# draws PowerBASIC's random numbers
    Given the program tests/fixtures/powerbasic/runtime/RANDOM.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals RANDOM.expected after removing trailing blanks

  Scenario: Graphics are refused by name
    Given the PowerBASIC line "SCREEN 12"
    When it is imported
    Then the import fails with PLY1201 naming "SCREEN"
