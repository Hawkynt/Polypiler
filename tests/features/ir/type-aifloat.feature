@Layer.core
Feature: Reduced-precision floats
  The quantized-weight formats of #889: e4m3 (NaN but no infinity), e2m1 (neither), the power-of-two
  scale e8m0, bf16 (the top half of f32) and the mxfp4 block of e2m1 elements under one e8m0 scale.
  Every encoding decodes exactly, a value encodes rounded once in the stated mode, and what happens
  above the largest finite value is the range policy's choice.

  Scenario Outline: Reference encodings decode exactly
    When the <type> bit pattern <bits> is converted to f32
    Then the result is <value>

    Examples:
      | type | bits   | value |
      | e4m3 | 0x38   | 1.0   |
      | e4m3 | 0x7E   | 448.0 |
      | e4m3 | 0x7F   | NaN   |
      | e2m1 | 0x2    | 1.0   |
      | e2m1 | 0x7    | 6.0   |
      | e2m1 | 0xF    | -6.0  |
      | bf16 | 0x3F80 | 1.0   |
      | e8m0 | 0x7F   | 1.0   |

  Scenario Outline: Overflow on encode follows the range policy
    When the f32 value 1000.0 is converted to e4m3 with [rne, <policy>]
    Then the bit pattern is <bits>

    Examples:
      | policy | bits |
      | sat    | 0x7E |
      | ieee   | 0x7F |

  Scenario: BFloat16 conversion policies differ only in rounding
    When the f32 bit pattern 0x3F80C000 is converted to bf16 with [rtz, ieee] and with [rne, ieee]
    Then the bit patterns are 0x3F80 and 0x3F81

  Scenario: A block-scaled element cannot be decoded alone
    Given an element of an mxfp4<32> block
    When it is converted to f32 with FloatConvert
    Then verification fails with PLY0215

  Scenario: MX decoding applies the shared scale
    Given an mxfp4<2> block with scale e8m0 0x80 and elements 0x2 and 0x7
    When "MxDecode" is interpreted
    Then the f32 results are 2.0 and 12.0
