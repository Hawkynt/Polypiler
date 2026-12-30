@Layer.core
Feature: Catalogue index build

  The catalogue index is a derived file (#602): polypiler-tooling catalog build makes catalog/index.json from the
  reviewed documents of spec/catalog (and catalog/targets.json), the same input always gives the same bytes, and
  with --check a tree whose index differs from a rebuild is refused with PLY0902. The trees of
  tests/fixtures/catalog/store other than tree-a hold only what differs from tree-a and are laid over a copy of it.

  @EndToEnd
  Scenario: The index is built from the documents and is reproducible
    Given the tree "tests/fixtures/catalog/store/tree-a" without its index.json
    When "polypiler-tooling catalog build --spec spec/catalog --catalog catalog" runs twice in that tree
    Then both runs exit 0 and print "catalog/index.json: 2 entries (1 deprecated omitted)"
    And the SHA-256 of catalog/index.json is the same after both runs and equals that of the expected index
    And the index lists "checksum.adler32" before "demo.arithmetic.sum32" and does not contain "demo.old.gone"
    And entry "demo.arithmetic.sum32" has the target javascript/node-es2022 in state "verified"

  @EndToEnd
  Scenario: A stale index fails the check and is left untouched
    Given the tree "tests/fixtures/catalog/store/tree-stale"
    When "polypiler-tooling catalog build --check" runs in that tree
    Then the exit code is 1
    And stderr contains "PLY0902: catalogue index 'catalog/index.json' is stale or inconsistent: entry 'demo.arithmetic.sum32' is missing from the index"
    And catalog/index.json has the same SHA-256 as before

  @EndToEnd
  Scenario: An unreferenced vector file is refused
    Given the tree "tests/fixtures/catalog/store/tree-orphan" with the extra file "catalog/vectors/demo.nothing.vectors.json"
    When "polypiler-tooling catalog build" runs in that tree
    Then the exit code is 1
    And stderr contains "vector file 'vectors/demo.nothing.vectors.json' is referenced by no entry"
    And no index.json is written

  Scenario Outline: Inline vectors are limited to 1024 bytes
    Given a document whose first vector has an input of <bytes> bytes
    When the index is built
    Then the build <outcome>

    Examples:
      | bytes | outcome                                                           |
      | 1024  | succeeds                                                          |
      | 1025  | fails with "vector of 1025 bytes must be a vector set"            |
