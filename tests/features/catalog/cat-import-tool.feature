@ExternalInterop @Layer.core
Feature: Import a source family into the catalogue

  polypiler-tooling catalog import (#600) reads a reviewed family descriptor, finds each file at its pin, bounds
  what it takes by the file's licence, extracts vectors by running code out of process in the sandbox, and writes
  spec/catalog/<id path>.yaml. Every scenario runs the real executable in a temporary tree that holds the licence
  policy, the corpus manifest, the toolchain lock, the extractor scripts and tests/fixtures/catalog/import; a
  scenario that runs an extractor needs node or python and a sandbox that isolates, and is inconclusive without.

  Scenario: Embedded test cases are extracted by running the upstream file out of process
    Given the corpus file "Cipher/algorithms/checksum/adler.js" of "Hawkynt/Hawkynt.github.io" at "b3a8a8e92cbca83475986391c3cac56f0b185d29"
    And the family descriptor "tests/fixtures/catalog/import/cipher-adler.yaml" with take [identity, vectors, source]
    When "polypiler-tooling catalog import --family tests/fixtures/catalog/import/cipher-adler.yaml" runs
    Then the exit code is 0
    And "spec/catalog/checksum/adler32.yaml" lists 5 vectors of origin "upstream" and 1 of origin "published"
    And the upstream vector with input "6D65737361676520646967657374" has output "29750586"
    And the document has licence "LGPL-3.0-or-later", redistribution "notice-required" and a source artefact
    And no file below the repository contains a line of adler.js

  Scenario: An allowed source is taken with its notice obligation
    Given the family descriptor "tests/fixtures/catalog/import/demo.yaml" with take [identity, vectors, source]
    When the family is imported
    Then "spec/catalog/demo/checksum/fletcher16.yaml" has licence "LGPL-3.0-or-later", redistribution "notice-required" and a source artefact
    And its vector with input "6162636465" has output "C8F0" of origin "published"
    And a second run with --check exits 0

  Scenario: Taking source from a reference-only file is refused
    Given the family descriptor "tests/fixtures/catalog/import/take-source-reference-only.yaml" naming "tests/fixtures/catalog/import/src/reference_only.c" as "demo.reference.sample" with take [identity, vectors, source]
    When the family is imported
    Then the exit code is 8
    And stderr contains "PLY0904: 'demo.reference.sample': 'tests/fixtures/catalog/import/src/reference_only.c' is reference-only under licence 'GPL-2.0-only'; taking 'source' is not permitted"
    And no document is written

  Scenario: A normative entry with only upstream vectors is refused
    Given the family descriptor "tests/fixtures/catalog/import/only-upstream.yaml" whose entry has status "normative" and a single cipher-node extractor
    When the family is imported
    Then stderr contains "PLY0909: 'checksum.adler32' is normative but has no vector of origin 'published' or 'independent'"
    And the same descriptor with status "draft" is imported with exit code 0

  Scenario: A second family may add an alternate but not silently replace an identity
    Given "demo.checksum.fletcher16" already imported from family "demo"
    When the family "tests/fixtures/catalog/import/collision.yaml" defines the same ID with merge "none"
    Then stderr contains "PLY0905: 'demo.checksum.fletcher16' is already defined by family 'demo'"
    And with merge "alternate" the document gains one entry under alternates and keeps its source
