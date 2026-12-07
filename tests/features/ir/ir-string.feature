@Layer.core
Feature: Strings

  A string of the IR carries its encoding and every index and length names its unit (#379): the length
  of "né" is 3 code units of UTF-8, 2 scalars and 2 code units of UTF-16. Slicing inside a character, an
  ill-formed constant and strings of two encodings are caught, never translated into wrong offsets.

  Scenario Outline: Length depends on encoding and unit
    Given the string "<text>" as <type>
    When "StrLen.uptr[unit=<unit>]" is interpreted
    Then the result is <len>

    Examples:
      | text | type            | unit     | len |
      | né   | string<utf8>    | codeunit | 3   |
      | né   | string<utf8>    | scalar   | 2   |
      | né   | string<utf16le> | codeunit | 2   |
      | 😀   | string<utf16le> | codeunit | 2   |
      | 😀   | string<utf8>    | codeunit | 4   |
      | 😀   | string<utf8>    | scalar   | 1   |

  Scenario Outline: Slicing inside a character follows the boundary rule
    Given the string "né" as string<utf8>
    When "StrSlice[unit=codeunit, bounds, boundary=<rule>] %s, 0, 2" is interpreted
    Then the outcome is <result>

    Examples:
      | rule             | result                                   |
      | trap InvalidCast | the trap InvalidCast                     |
      | allow            | an unvalidated string of the units 6E C3 |

  Scenario: Malformed input is refused or replaced
    Given the bytes 6E C3 28
    Then "StrFromUnits.string<utf8>[validate trap InvalidCast]" gives the trap InvalidCast
    And "StrFromUnits.string<utf8>[lossy]" gives the string of the scalars U+006E, U+FFFD, U+0028

  Scenario: Ordinal comparison is by code unit
    Given a = U+FF5E and b = U+1F600
    Then "StrCmp.i32[ordinal]" of a and b as string<utf16le> is positive
    And "StrCmp.i32[ordinal]" of a and b as string<utf8> is negative

  Scenario: Strings of different encodings do not mix
    Given the IR "%c = StrConcat %a, %b" with a of type string<utf8> and b of type string<utf16le>
    When the module is verified
    Then verification fails with PLY0172

  Scenario: A malformed constant is rejected
    Given the constant string<utf8>("\xC3\x28")
    When the module is verified
    Then verification fails with PLY0173 at code unit 0
