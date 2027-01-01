@Layer.basic
Feature: PowerBASIC $ERROR checks
  $ERROR NUMERIC, OVERFLOW, BOUNDS and STACK raise the errors 6, 9 and 201 (#2465), as PB-Compiler's
  build raises them.

  Scenario: Without $ERROR an INTEGER sum wraps at its store
    Given the PowerBASIC line "a% = 32767 : b% = a% + 1 : PRINT b%"
    When it is imported and run
    Then it prints "-32768"

  @EndToEnd
  Scenario: The checks translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/errors/CHECKS.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals CHECKS.expected after removing trailing blanks
