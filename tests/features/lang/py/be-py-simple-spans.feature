@Layer.pyperl
Feature: Short Python for simple spans
  A span a function only measures and reads or writes by index is whatever its caller has, bytes, a
  bytearray or a list; the class of a view is written only where a part of a span is taken, and only
  with the members the module can reach (#4573).

  Scenario: Adding up a span needs no view class
    Given the span method "int Of(ReadOnlySpan<byte> d) { var s = 0; foreach (var b in d) s += b; return s; }"
    When the span method is translated to Python
    Then the Python of the span method contains "for b in d:"
    And the Python of the span method does not contain "_PlyView"
    And the Python of the span method does not contain "_ply_"
    And in Python "of(bytes([1, 2, 3]))" is "6"
    And in Python "of([])" is "0"

  Scenario: A slice that is written still has its view
    Given the span method "void Fill(Span<byte> d) { d.Slice(2, 3).Fill(7); }"
    When the span method is translated to Python
    Then the Python of the span method contains "class _PlyView:"
    And the Python of the span method does not contain "_ply_read_bytes"
    And in Python "[data := bytearray(6), fill(data), list(data)][2]" is "[0, 0, 7, 7, 7, 0]"

  Scenario: An index that may be negative does not count from the end
    Given the span method "int At(ReadOnlySpan<byte> d, int i) { return d[i]; }"
    When the span method is translated to Python
    Then in Python "at(b'abc', 2)" is "99"
    And in Python "at(b'abc', -1)" raises "IndexError"
    And in Python "at(b'abc', 3)" raises "IndexError"
