@Layer.basic
Feature: PowerBASIC numerics as the x87 computes them
  FIX and BCD are decimal types, the internal variables start as PowerBASIC's, and integer arithmetic
  is the real PowerBASIC types it (#246), as PB-Compiler's build computes and prints them.

  Scenario: A FIX rounds to two fraction digits
    Given the PowerBASIC line "f@ = 2.555 : g@ = 10 : h@ = 3 : PRINT f@; g@ / h@; SIZEOF(f@)"
    When it is imported and run
    Then it prints " 2.56  3.33333333333333  8"

  Scenario: Integer products in an expression are not wrapped
    Given the PowerBASIC line "A% = 30000 : PRINT A% * A%"
    When it is imported and run
    Then it prints " 9E+8"

  Scenario: The internal variables describe the screen
    Given the PowerBASIC line "PRINT pbvScrnCols; pbvFixDigits"
    When it is imported and run
    Then it prints " 80  2"

  @EndToEnd
  Scenario: The numeric program translated to C# prints what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/numeric/NUMERIC.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals NUMERIC.expected after removing trailing blanks
