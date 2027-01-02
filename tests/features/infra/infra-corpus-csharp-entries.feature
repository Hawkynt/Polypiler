@EndToEnd @Layer.corpus
Feature: Entries of the pinned C# corpus are held against the original run by dotnet

  Scenario Outline: A pinned class gives the results of the original
    Given the pinned C# corpus
    When the entry "<entry>" is checked on "csharp"
    Then every case of "csharp" passes
    And the call "<call>" gave "<result>"

    Examples:
      | entry                    | call                                           | result                                   |
      | checksum.fnv             | Compute1A_32 666f6f626172 2166136261           | 3214735720                               |
      | codec.lzf-decompress     | Decompress 016a75 2                            | 6a75                                     |
      | codec.lzav               | Compress 6d6f64656c2062726f                    | 35096d6f64656c2062726f                   |
      | image.pcx-rle            | Decompress c4050a 5                            | 050505050a                               |
      | hash.ripemd160           | Compute 616263                                 | 8eb208f7e05d987a9b044a8e98c6b087f15a0bfc |
      | image.fun-painter-rle    | Unpack 000505 0 5                              | 0505050505                               |
      | codec.snappy             | Decompress 0c086162631503                      | 616263616263616263616263                 |
      | codec.lz4-block          | Decompress 3561626303005068656c6c6f 17         | 61626361626361626361626368656c6c6f       |
      | codec.lzrw3              | Decompress 0000000001000f00                    | 313233343536373839303132333435363738     |
      | codec.fastlz             | Decompress 026162638002 9                      | 616263616263616263                       |
      | transform.bwt            | Forward 62616e616e61                           | 030000006e6e62616161                     |
      | entropy.golomb-rice      | Encode 0a 3                                    | 90                                       |
      | entropy.exp-golomb       | Encode 00010203 0                              | a640                                     |
      | image.bmp-rle            | Decode 0304000109040001 4 3 8 1                | 040404000000000000000000                 |
      | codec.refpack-decompress | Decompress 10fb000007e0414243440003fc          | 41424344414243                           |
      | checksum.mpeg2-crc32     | Compute 313233343536373839                     | 58124007                                 |
      | image.xbox-swizzle       | Swizzle 000102030405060708090a0b0c0d0e0f 4 4 1 | 000104050203060708090c0d0a0b0e0f         |
      | codec.mpq-sparse         | Decompress 0000000c8261626306 12               | 616263000000000000000000                 |
      | codec.macrium-prex       | Decode 010000004f004142 5                      | 4141414142                               |
      | codec.stac-lzs           | Compress 414241424142                          | 2090b0540000                             |
      | hash.xxhash64            | InParts 616263 0                               | 4952883123889572249                      |

  Scenario: An input the original rejects is rejected by the translation
    Given the pinned C# corpus
    When the entry "image.wbmp-integer" is checked on "csharp"
    Then every case of "csharp" passes
    And the original and "csharp" both throw on "Encode -1"

  Scenario: An index behind the end of the block is rejected
    Given the pinned C# corpus
    When the entry "transform.bwt" is checked on "csharp"
    Then every case of "csharp" passes
    And the original and "csharp" both throw on "Inverse 060000006e6e62616161"

  Scenario: An indexer of an interface is read through a type parameter
    Given the pinned C# corpus
    When the entry "transform.suffix-array" is checked on "csharp"
    Then every case of "csharp" passes

  Scenario: A stream that ends before its declared length is rejected
    Given the pinned C# corpus
    When the entry "codec.refpack-decompress" is checked on "csharp"
    Then every case of "csharp" passes
    And the original and "csharp" both throw on "Decompress 10fb000005e041424344fc"

  Scenario: A copy in front of the first byte is rejected
    Given the pinned C# corpus
    When the entry "codec.macrium-prex" is checked on "csharp"
    Then every case of "csharp" passes
    And the original and "csharp" both throw on "Decode 010000000400 4"

  Scenario: A published value the original does not give stops the entry
    Given the pinned C# corpus
    And the entry "checksum.dms" expects "0xBB3E" of the first published value
    When the entry "checksum.dms" is checked on "csharp"
    Then the check fails with "the original gives 47933 for Compute(313233343536373839), the vector expects 0xBB3E"
