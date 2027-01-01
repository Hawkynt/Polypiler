@Layer.basic
Feature: PowerBASIC string and environment functions
  TALLY, EXTRACT$, REMOVE$, VERIFY, REPLACE and ANY search a string as PB-Compiler's runtime searches
  it (#2405), and ENVIRON$ reads the host's environment.

  Scenario: TALLY counts a string and a set of characters
    Given the PowerBASIC line "a$ = \"the cat sat on the mat\" : PRINT TALLY(a$, \"at\"); TALLY(a$, ANY \"aeiou\")"
    When it is imported and run
    Then it prints " 3  6"

  Scenario: A missing environment variable is empty
    Given the PowerBASIC line "PRINT ENVIRON$(\"NOSUCHVAR_PB\") = \"\""
    When it is imported and run
    Then it prints "-1"

  @EndToEnd
  Scenario: The string functions translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/strings/STRINGS.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals STRINGS.expected after removing trailing blanks
