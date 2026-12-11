@Layer.core
Feature: polypiler search

  polypiler search turns a name somebody remembers into the catalogue ID generate takes (#636). Every
  scenario runs in a workspace that holds tests/fixtures/cli/search and whose catalog/index.json is
  tests/fixtures/cli/search/catalog/index.json, so a command line without --catalog reads the fixture
  catalogue, as --catalog tests/fixtures/cli/search/catalog does.

  Scenario: A name finds its catalogue ID
    When I run "polypiler search Floyd-Steinberg --language rust"
    Then the exit code is 0
    And stdout line 1 is "color.dithering.floyd-steinberg  Floyd-Steinberg dithering  [csharp → rust, perl]"
    And stdout line 2 is "1 result(s)"

  Scenario: Results are ranked by score, then by ID
    When I run "polypiler search checksum"
    Then the exit code is 0
    And the result IDs in order are "checksum.adler32", "checksum.fletcher16", "hash.crc32"

  Scenario: Every term must match
    When I run "polypiler search 'zlib crc'"
    Then the exit code is 0
    And the result IDs in order are "hash.crc32"

  Scenario: The language filter hides entries without evidence for that language
    When I run "polypiler search checksum --language rust"
    Then the exit code is 0
    And the result IDs in order are "hash.crc32"

  Scenario: No match is an answer, not an error
    When I run "polypiler search blowfish"
    Then the exit code is 0
    And stdout is "no algorithm matches 'blowfish'"

  Scenario: A missing catalogue is reported
    When I run "polypiler search adler --catalog tests/fixtures/cli/search/absent"
    Then the exit code is 1
    And stderr contains "error PLY0018: catalogue index 'tests/fixtures/cli/search/absent' not found"

  Scenario: A query without letters or digits is refused
    When I run "polypiler search -- -.-"
    Then the exit code is 2
    And stderr contains "error PLY0003: the query must contain at least one letter or digit"
