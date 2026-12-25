@EndToEnd @Layer.corpus
Feature: Entries of the pinned C# corpus are held against the original run by dotnet

  Scenario Outline: A pinned class gives the results of the original
    Given the pinned C# corpus
    When the entry "<entry>" is checked on "csharp"
    Then every case of "csharp" passes
    And the call "<call>" gave "<result>"

    Examples:
      | entry                | call                                 | result     |
      | checksum.fnv         | Compute1A_32 666f6f626172 2166136261 | 3214735720 |
      | codec.lzf-decompress | Decompress 016a75 2                  | 6a75       |

  Scenario: A published value the original does not give stops the entry
    Given the pinned C# corpus
    And the entry "checksum.dms" expects "0xBB3E" of the first published value
    When the entry "checksum.dms" is checked on "csharp"
    Then the check fails with "the original gives 47933 for Compute(313233343536373839), the vector expects 0xBB3E"
