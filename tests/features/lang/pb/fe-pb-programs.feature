@Layer.basic
Feature: PowerBASIC 3.5 programs translate to C#
  The PowerBASIC frontend (#2348) imports whole PowerBASIC 3.5 programs with its own parser and lowers
  them to typed IR; the C# backend makes a program of them that prints what the DOS build printed.
  What the frontend does not import yet is refused with PLY1201, naming the construct.

  @EndToEnd
  Scenario: A PB-Compiler test program prints what the DOS build printed
    Given the program tests/fixtures/powerbasic/programs/SUBFN.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals SUBFN.expected after removing trailing blanks

  Scenario: Integer arithmetic is wide and wraps at the store
    Given the PowerBASIC line "DIM w1 AS WORD, w2 AS WORD, s AS LONG : w1 = 50000 : w2 = 40000 : s = w1 + w2 : PRINT s"
    When it is imported and run
    Then it prints " 90000"

  Scenario: An unimported statement is named
    Given the PowerBASIC line "OUT &H3F8, 65"
    When it is imported
    Then the import fails with PLY1201 naming "OUT"

  Scenario: ON ERROR RESUME NEXT goes on after the statement that failed, with its error in ERR
    Given the PowerBASIC line "ON ERROR RESUME NEXT : ERROR 7 : PRINT ERR; : ERRCLEAR : PRINT ERR"
    When it is imported and run
    Then it prints " 7  0"

  @EndToEnd
  Scenario: EXIT FAR translated to C# goes on at the label of EXIT FAR AT, out of the procedures called since
    Given the program tests/fixtures/powerbasic/errors/EXITFAR.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals EXITFAR.expected after removing trailing blanks
