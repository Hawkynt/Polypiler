@EndToEnd
Feature: Whole folders of the C# corpus are held against the original run by dotnet
  A folder entry of tooling/corpus/csharp.yaml (#4572) gives every file of a folder, unchanged, to
  "polypiler translate <folder> --implicit-usings", and records what each target made of it.

  @Layer.corpus
  Scenario Outline: A pinned folder agrees with the original on every input
    Given the pinned C# corpus
    When the folder entry "<folder>" runs for "<target>"
    Then every generated input gives the same bytes as the original

    Examples:
      | folder        | target            |
      | folder.snappy | csharp,javascript |
      | folder.lzrle  | csharp,javascript |
      | folder.lzss   | csharp,javascript |
      | folder.lz4    | csharp,javascript |

  @Layer.go
  Scenario: A folder translates to Go and agrees with the original
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    When the folder entry "mini.folder" runs for "go"
    Then every generated input gives the same bytes as the original

  @Layer.core
  Scenario: A folder that stops passing fails the run
    Given the C# corpus of "tests/fixtures/infra/csharp-mini"
    And the folder "mini.folder" is recorded as "passes" on "csharp" and holds a file that is refused
    When the folder entry "mini.folder" runs for "csharp"
    Then the exit code is not 0
    And the error names "mini.folder on csharp is recorded as 'passes'" and "is 'refused'"
