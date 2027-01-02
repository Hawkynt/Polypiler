@Layer.basic
Feature: PowerBASIC statements and operators of the differential battery
  BIT SET, BIT RESET and BIT TOGGLE, records compared with = and <>, SIZEOF, CVI at a position, bounds
  written with a colon, the DIM modifiers, comparison operators written with a blank and names with a
  period read as PB-Compiler reads them (#2408), ARRAY SORT and ARRAY SCAN (#2356), and FIELD and SETEOF (#2352).

  Scenario: BIT SET and BIT RESET change one bit
    Given the PowerBASIC line "w% = 0 : BIT SET w%, 3 : BIT SET w%, 0 : BIT RESET w%, 0 : PRINT w%"
    When it is imported and run
    Then it prints " 8"

  Scenario: A FIELD variable moves with a bare PUT and GET
    Given the PowerBASIC line "OPEN \"PB_FIELD.DAT\" FOR RANDOM AS #1 LEN = 6 : FIELD #1, 2 AS a$, 4 AS b$ : LSET a$ = \"x\" : RSET b$ = \"7\" : PUT #1, 1 : LSET a$ = \"\" : GET #1, 1 : PRINT \"[\"; a$; b$; \"]\" : CLOSE #1 : KILL \"PB_FIELD.DAT\""
    When it is imported and run
    Then it prints "[x    7]"

  Scenario: A name with a period is one variable
    Given the PowerBASIC line "Max.X = 319 : Max.Y = 199 : PRINT Max.X + Max.Y"
    When it is imported and run
    Then it prints " 518"

  Scenario: The first argument of a statement call starts with a parenthesis
    Given the PowerBASIC line "i% = 3 : S (i% + 1) * 2 : S (i%) : SUB S(BYVAL a%) : PRINT a%; : END SUB"
    When it is imported and run
    Then it prints " 8  3"

  Scenario: ARRAY SORT orders the elements and ARRAY SCAN finds one
    Given the PowerBASIC line "DIM a%(3) : a%(0) = 4 : a%(1) = 1 : a%(2) = 3 : ARRAY SORT a%() : ARRAY SCAN a%(), = 3, TO f% : PRINT a%(0); a%(3); f%"
    When it is imported and run
    Then it prints " 0  4  3"

  @EndToEnd
  Scenario: ARRAY SORT and ARRAY SCAN translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/arrays/SORTSCAN.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals SORTSCAN.expected after removing trailing blanks

  Scenario: A STATIC dynamic array keeps its elements from one call to the next
    Given the PowerBASIC line "CALL Tally : CALL Tally : SUB Tally : STATIC t%() : REDIM PRESERVE t%(UBOUND(t%) + 1) : t%(UBOUND(t%)) = 7 : PRINT UBOUND(t%); t%(0); : END SUB"
    When it is imported and run
    Then it prints " 0  7  1  7"

  @EndToEnd
  Scenario: STATIC and shared dynamic arrays translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/arrays/SHARRAY.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals SHARRAY.expected after removing trailing blanks

  @EndToEnd
  Scenario: FIELD and SETEOF translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/files/FIELDS2.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals FIELDS2.expected after removing trailing blanks

  @EndToEnd
  Scenario: The statements translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/gaps/GAPS.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals GAPS.expected after removing trailing blanks
