@Layer.basic
Feature: PowerBASIC low-level constructs
  ASCIIZ strings, pointers, COMMON, $LINK units, PEEK and POKE, REG and inline assembler read as
  PB-Compiler reads them (#2358).

  Scenario: An ASCIIZ string keeps the characters before its NUL byte
    Given the PowerBASIC line "DIM z AS ASCIIZ * 6 : z = \"HelloWorld\" : PRINT z; LEN(z); SIZEOF(z)"
    When it is imported and run
    Then it prints "Hello 5  6"

  @EndToEnd
  Scenario: ASCIIZ strings translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/strings/ASCIIZ.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals ASCIIZ.expected after removing trailing blanks
