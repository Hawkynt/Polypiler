@EndToEnd @Layer.basic
Feature: Spans in PowerBASIC
  A C# span in a variable is the array it views, the index of its first element and its length (#4574). A
  span that is all of an array at every call is the array alone; the public function of one that takes parts
  takes the array. The expected values are those the C# compiler's build gives.

  Scenario Outline: A checksum over a span is translated
    Given the C# class SpanParameters with methods over ReadOnlySpan<byte>
    When it is translated to PowerBASIC for "powerbasic/<dialect>"
    Then "Sum" of the bytes 1, 2, 3 is 6
    And "Adler" of the text "Wikipedia" is 300286872

    Examples:
      | dialect |
      | pb35    |
      | pb36    |

  Scenario: An index behind a part of an array traps
    Given the C# class SpanParameters with methods over ReadOnlySpan<byte>
    When it is translated to PowerBASIC for "powerbasic/pb35"
    Then element 2 of the 2 bytes from 1 on of a longer array is the trap of an index outside the array

  Scenario: A reinterpreted span is still refused
    Given a C# method that reads MemoryMarshal.Cast<byte, uint> of a span
    When it is translated to PowerBASIC for "powerbasic/pb35"
    Then it is refused with "PLY1250" or "PLY1251"
