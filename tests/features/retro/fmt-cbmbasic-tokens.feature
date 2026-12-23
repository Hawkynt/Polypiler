@Layer.core
Feature: C64 BASIC V2 token codec

  A line's content bytes list as the text LIST shows, and the text tokenizes back as the ROM crunches a
  typed line. The petcat differential of every fixture is CbmBasicPetcatTests in the layer basic.

  Scenario Outline: Content bytes detokenize to the listing text and tokenize back
    Given the content bytes "<bytes>" of line 10 in dialect "c64-basic-v2"
    When they are detokenized
    Then the listing line is "<text>"
    And tokenizing "<text>" yields the bytes "<bytes>"

    Examples:
      | bytes                                        | text                    |
      | 99 20 22 48 49 22                            | 10 PRINT "HI"           |
      | 89 20 31 30                                  | 10 GOTO 10              |
      | CB 20 A4 20 31 30                            | 10 GO TO 10             |
      | 41 B2 C2 28 35 33 32 38 30 29 AA 31          | 10 A=PEEK(53280)+1      |
      | 8F 20 50 52 49 4E 54                         | 10 REM PRINT            |
      | 83 20 50 52 49 4E 54 2C 22 41 3A 42 22 3A 99 | 10 DATA PRINT,"A:B":PRINT |
      | 41 B2 FF                                     | 10 A={pi}               |

  Scenario: A keyword inside a string stays text
    When the listing line '10 PRINT "PRINT"' is tokenized
    Then the bytes are "99 20 22 50 52 49 4E 54 22"

  Scenario: The question mark abbreviates PRINT only when tokenizing
    When the listing line '10 ?"X"' is tokenized
    Then the bytes are "99 22 58 22"
    And detokenizing those bytes gives '10 PRINT"X"'

  Scenario: Keywords are found inside identifiers, as on the machine
    When the listing line "10 FOR I=1 TOTAL" is tokenized
    Then the bytes are "81 20 49 B2 31 20 A4 54 41 4C"

  Scenario: A control code in a string round-trips through an escape
    Given the content bytes "99 22 93 22"
    When they are detokenized
    Then the listing line is '10 PRINT"{$93}"'
    And tokenizing that line yields the bytes "99 22 93 22"

  Scenario: A token of another dialect is refused
    Given the content bytes "FE 02 31" of line 10 in dialect "c64-basic-v2"
    When they are detokenized
    Then the diagnostic PLY3910 is reported with "line 10: byte $FE is not a token of dialect 'c64-basic-v2'"

  Scenario: A character without a PETSCII code is refused
    When the listing line '10 PRINT "é"' is tokenized
    Then the diagnostic PLY3911 is reported with "character U+00E9 has no PETSCII code"
