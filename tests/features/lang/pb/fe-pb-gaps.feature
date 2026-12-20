@Layer.basic
Feature: PowerBASIC statements and operators of the differential battery
  BIT SET, BIT RESET and BIT TOGGLE, records compared with = and <>, SIZEOF, CVI at a position, bounds
  written with a colon, the DIM modifiers, comparison operators written with a blank and names with a
  period read as PB-Compiler reads them (#2408).

  Scenario: BIT SET and BIT RESET change one bit
    Given the PowerBASIC line "w% = 0 : BIT SET w%, 3 : BIT SET w%, 0 : BIT RESET w%, 0 : PRINT w%"
    When it is imported and run
    Then it prints " 8"

  Scenario: A name with a period is one variable
    Given the PowerBASIC line "Max.X = 319 : Max.Y = 199 : PRINT Max.X + Max.Y"
    When it is imported and run
    Then it prints " 518"

  @EndToEnd
  Scenario: The statements translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/gaps/GAPS.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals GAPS.expected after removing trailing blanks
