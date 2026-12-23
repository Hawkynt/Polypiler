@Layer.core
Feature: Overlays and bit casts

  Scenario Outline: BitCast preserves bits
    When "<op>" is interpreted
    Then the result is <result>

    Examples:
      | op                              | result             |
      | BitCast.u32 (f32 1.0)           | 0x3F800000         |
      | BitCast.f32 (u32 0xC0000000)    | -2.0               |
      | BitCast.u64 (f64 -0.0)          | 0x8000000000000000 |

  Scenario Outline: A union read sees the stored bytes in the profile's byte order
    Given "type W = union { word: u32, bytes: array<u8, 4> }" and a stored word 0x11223344
    When the member bytes is read on a <order>-endian profile
    Then the bytes are <bytes>

    Examples:
      | order  | bytes       |
      | little | 44 33 22 11 |
      | big    | 11 22 33 44 |

  Scenario: A byte slice reinterpreted as words drops the remainder
    Given a slice of 10 bytes aligned to 4
    When "ReinterpretSlice.slice<u32>[bounds trap InvalidCast] %bytes" is interpreted
    Then the result has 2 elements

  Scenario: A misaligned reinterpretation traps
    Given a ptr<u8> at byte offset 1 of a 16-byte region aligned to 4
    When "Reinterpret.ptr<u32>[bounds trap InvalidCast] %p" is interpreted
    Then the outcome is the trap InvalidCast

  Scenario: Widths must match
    Given the IR "%x = BitCast.u32 %d" with d of type f64
    When the module is verified
    Then verification fails with PLY0159

  Scenario: A destination with invalid patterns needs validation
    Given "%b = BitCast.bcd8 %u" with u of type u8
    When the module is verified
    Then verification fails with PLY0161
    And "BitCast.bcd8[validate trap InvalidCast] %u" with u = 0x1A gives the trap InvalidCast

  Scenario: Strict C aliasing forbids the read
    Given a module with aliasing(strict-c) and a load of f32 through an OverlayView of a region last stored as u32
    When the module is verified
    Then verification fails with PLY0161
