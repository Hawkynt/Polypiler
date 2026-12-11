@Layer.core
Feature: Streams

  Scenario: Reads advance the position and end with zero
    Given "%s = StreamOver.stream<u8, rsl> %data" over the bytes 10, 20, 30, 40, 50 and a 2-element destination slice
    When StreamRead is interpreted four times
    Then the counts are 2, 2, 1, 0 and the destination held (10, 20), (30, 40), (50, 40), (50, 40)
    And "StreamPos.u64 %s" is 5

  Scenario: A short read is not end of data
    Given a ChunkedStreamModel with chunk 3 over 8 bytes and an 8-element destination
    When StreamRead is interpreted three times
    Then the counts are 3, 3, 2

  Scenario: ReadExact loops over short reads and traps at a premature end
    Given the same chunked stream over 8 bytes
    Then "StreamReadExact[trap InvalidOperation]" into 8 elements fills all 8
    And a following "StreamReadExact[trap InvalidOperation]" into 1 element gives the trap InvalidOperation

  Scenario: Seeking repositions a seekable stream
    Given the 5-byte stream above
    When "StreamSeek %s, 3" and then StreamRead into 2 elements are interpreted
    Then the destination holds 40, 50

  Scenario: Seeking a forward-only stream is rejected at verification
    Given %s of type stream<u8, r>
    When "StreamSeek %s, 0" is verified
    Then verification fails with PLY0170 naming the capability "s"

  Scenario: Writing to a read-only stream is rejected
    Given %s of type stream<u8, r>
    When "StreamWrite %s, %bytes" is verified
    Then verification fails with PLY0170 naming the capability "w"
