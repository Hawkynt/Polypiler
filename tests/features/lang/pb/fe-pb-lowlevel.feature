@Layer.basic
Feature: PowerBASIC low-level constructs
  ASCIIZ strings, unions, pointers, COMMON, $LINK units, PEEK and POKE, REG and inline assembler read as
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

  Scenario: An array laid over memory with DIM AT shares its bytes with PEEK
    Given the PowerBASIC line "DIM v%(0 TO 3) AT &HB800 : v%(1) = 16706 : DEF SEG = &HB800 : PRINT PEEK(2); PEEK(3)"
    When it is imported and run
    Then it prints " 66  65"

  @EndToEnd
  Scenario: Memory by segment and offset translated to C# prints what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/lowlevel/PEEKPOKE.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals PEEKPOKE.expected after removing trailing blanks

  Scenario: A pointer reads and writes the variable it points at
    Given the PowerBASIC line "DIM p AS INTEGER PTR : x% = 11 : p = VARPTR32(x%) : @p = @p + 31 : PRINT x%"
    When it is imported and run
    Then it prints " 42"

  @EndToEnd
  Scenario: Pointers translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/lowlevel/POINTERS.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals POINTERS.expected after removing trailing blanks

  Scenario: The fields of a UNION share their bytes
    Given the PowerBASIC line "UNION U : l AS LONG : b(0 TO 3) AS BYTE : END UNION : DIM u AS U : u.l = 258 : PRINT u.b(0); u.b(1); LEN(u)"
    When it is imported and run
    Then it prints " 2  1  4"

  @EndToEnd
  Scenario: Unions translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/lowlevel/UNIONS.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals UNIONS.expected after removing trailing blanks

  Scenario: A VIRTUAL array takes expanded memory, which FRE(-11) counts
    Given the PowerBASIC line "e& = FRE(-11) : DIM VIRTUAL v(1 TO 4096) AS LONG : PRINT e& - FRE(-11); FRE(0)"
    When it is imported and run
    Then it prints " 16384  32767"

  @EndToEnd
  Scenario: Memory models translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/lowlevel/MEMMODEL.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals MEMMODEL.expected after removing trailing blanks

  @EndToEnd
  Scenario: A $LINK unit's public function is called
    Given the program tests/fixtures/powerbasic/programs/LINKDEMO.BAS
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals LINKDEMO.expected after removing trailing blanks

  Scenario: CHAIN to another program is error 53
    Given the PowerBASIC line "COMMON a% : ON ERROR RESUME NEXT : CHAIN \"B.EXE\" : PRINT ERR"
    When it is imported and run
    Then it prints " 53"

  Scenario: CHAIN in a procedure is refused by name
    Given the PowerBASIC line "SUB S : CHAIN \"B.EXE\" : END SUB"
    When it is imported
    Then the import fails with PLY1201 naming "CHAIN in a SUB or FUNCTION"

  Scenario: CALL INTERRUPT answers a DOS service in the registers REG reads
    Given the PowerBASIC line "REG 1, &H3000 : CALL INTERRUPT &H21 : PRINT REG(1) AND &HFF"
    When it is imported and run
    Then it prints " 5"

  Scenario: An interrupt with hardware effects is refused
    Given the PowerBASIC line "CALL INTERRUPT &H13"
    When it is imported
    Then the import fails with PLY1201 naming "CALL INTERRUPT"

  @EndToEnd
  Scenario: DOS and BIOS services translated to C# print what PB-Compiler's build prints
    Given the program tests/fixtures/powerbasic/lowlevel/INTRPTS.BAS with the input INTRPTS.IN
    When it is translated with --from powerbasic --to csharp and the C# program runs
    Then its standard output equals INTRPTS.expected after removing trailing blanks
