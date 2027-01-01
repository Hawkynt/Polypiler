@Layer.basic
Feature: PowerBASIC keyboard input
  The console's INPUT, LINE INPUT, INPUT$ and INKEY$ of a PowerBASIC program (#2353) read standard input,
  as PB-Compiler's runtime reads it: INPUT a field at a time, as INPUT # reads a file.

  @EndToEnd
  Scenario: INPUT reads its fields from standard input
    Given the program tests/fixtures/powerbasic/programs/INPUTS.BAS with the input INPUTS.IN
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals INPUTS.expected after removing trailing blanks

  Scenario: ON KEY is refused by name
    Given the PowerBASIC line "ON KEY(1) GOSUB 10"
    When it is imported
    Then the import fails with PLY1201 naming "ON KEY"
