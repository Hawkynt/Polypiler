@Layer.core
Feature: Semantic type registry
  The type registry (#133) resolves a canonical spelling to the descriptor of what the bits mean, the
  names languages give types to the same descriptor, and a pair of types to the conversion contract
  registered for it, if any. Spellings and names are exact; equal sizes never imply a conversion.

  Scenario Outline: Spellings resolve to descriptors
    When "<spelling>" is resolved
    Then the family is <family>, the storage is <bits> bits and the signedness parameter is <signed>

    Examples:
      | spelling | family  | bits | signed |
      | u8       | Integer | 8    | false  |
      | i64      | Integer | 64   | true   |
      | u17      | Integer | 17   | false  |
      | u4096    | Integer | 4096 | false  |

  Scenario: Names from different languages meet in one type
    When "csharp:uint", "c:uint32_t", "pb:DWORD" and "bitbench:dword" are resolved as aliases
    Then all four return the descriptor of "u32"

  Scenario: Same size does not mean convertible
    Given the registered types "u32" and a test type "opaque32" of 32 storage bits
    When the conversion from "u32" to "opaque32" is looked up
    Then no contract is returned
    And requiring it reports PLY0203

  Scenario: An alias that means different types needs its namespace
    Given the aliases "csharp:long" for i64 and "pb:long" for i32
    When "long" is resolved without a namespace
    Then resolution fails with PLY0204 listing "csharp:long, pb:long"

  Scenario: Unknown and duplicate types are refused
    When "q99.zz" is resolved
    Then resolution fails with PLY0200
    And registering a second descriptor with the id "u32" fails with PLY0201

  Scenario: A binding defaults to the semantic type on every layer
    When a RepresentationBinding is created for "i64"
    Then MinimumBits is 64 and Storage, Execution and Abi are "i64"

  Scenario: BitBench's integer table resolves completely
    Given the "Integer Types" table of the pinned BitBench ReadMe.md
    When every name and alias is resolved in the namespace "bitbench"
    Then each resolves to an Integer type with the listed bit count
