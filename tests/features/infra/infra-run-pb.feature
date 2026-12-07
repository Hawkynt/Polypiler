@EndToEnd @Layer.basic
Feature: PowerBASIC toolchain runner

  The PowerBASIC runner compiles with PB-Compiler's pbc at its pin and runs the DOS executable in
  DOSBox-X, through a driver generated for one exported procedure and checked against its DECLARE line;
  the images it compares are written by hand.

  Scenario Outline: One exported function is executed on a list of input images
    Given the file ADD16.BAS declaring "DECLARE FUNCTION Add16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)" with the body "Add16% = a + b"
    And the signature with the parameters a: i16 and b: i16 and the result i16
    When ExecuteFunction is called for the export "Add16" with the input images "02000300", "ff7f0100" and "f9ff0700"
    Then call <index> has the output image "<image>"
    And the driver printed exactly three lines

    Examples:
      | index | image |
      | 0     | 0500  |
      | 1     | 0080  |
      | 2     | 0000  |

  Scenario: A run-time error is one outcome, not a crash
    Given the file DIV16.BAS declaring "DECLARE FUNCTION Div16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)" with the body "Div16% = a \ b"
    When ExecuteFunction is called for the export "Div16" with the input images "01000000" and "07000200"
    Then the driver prints the lines "!divide-by-zero 11" and "0300"
    And the first outcome has the trap class divide-by-zero and the native name "11"

  Scenario: Strings and extended values travel as images of VER-IMAGES
    Given the file ADLER.BAS declaring "DECLARE FUNCTION Adler&(s AS STRING)" with the signature s: bytes -> i32
    And the file EXT3.BAS declaring "DECLARE FUNCTION Ext3##(BYVAL a AS INTEGER)" with the body "Ext3## = a / 3" and the signature a: i16 -> record{significand:u64,signexp:u16}
    When ExecuteFunction is called for "Adler" with the input image "0900000057696b697065646961" and for "Ext3" with the input image "0100"
    Then the output images are "9803e611" and "abaaaaaaaaaaaaaafd3f"

  Scenario: PB-Compiler's golden program reproduces its golden output
    Given the pinned program tests/ARITH.BAS
    When it is compiled and executed with the profile powerbasic/pb35
    Then the captured output equals tests/ARITH.expected after CR LF normalisation and stripping trailing blanks
    And its fifth line is " 1"

  Scenario: A wrong expectation is a mismatch with the PowerBASIC detail
    Given ADD16.BAS and a vector file whose only vector has inputHex "02000300" and expectedHex "0600"
    When RunVectors executes it
    Then the report fails with PLY0051 and PLY1294 "call 0: expected 6, actual 5"

  Scenario: A source PB-Compiler rejects is a build failure with its message
    Given the file BROKEN.BAS containing "PRINT 1 +"
    When it is compiled
    Then the result has the outcome BuildFailed with PLY0030 and PLY1291 naming BROKEN.BAS line 1
    And no executable is run

  Scenario: A signature that does not fit the DECLARE line is refused
    Given the file ADD16.BAS and a signature with the parameters a: i32 and b: i16 and the result i16
    When ExecuteFunction is called for the export "Add16"
    Then the operation fails with PLY1295 naming the parameter "a"
    And no program is compiled
