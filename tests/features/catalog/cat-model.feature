@Layer.core
Feature: Catalogue model and loader

  A catalogue directory (catalog/index.json and the vector files it names) becomes typed, immutable entries
  (#291): one stable ID per algorithm, its pinned source, exports, variants, vectors and licence. What the
  licence lets the source be used for, and the licence everything derived from it carries, are computed from
  the licence policy and never stored. An entry with a problem is never accepted, and a catalogue with a
  problem is not loaded.

  Scenario: A valid catalogue loads into typed entries
    Given the catalogue directory "tests/fixtures/catalog/model/good"
    When it is loaded with the repository's licence policy
    Then there are no problems and 3 entries in the order checksum.adler32, demo.arithmetic.restricted, demo.arithmetic.sum32
    And entry "checksum.adler32" has 3 vectors, the second with input 616263 and output 024D0127 of origin Independent
    And entry "checksum.adler32" has source commit "b3a8a8e92cbca83475986391c3cac56f0b185d29" and path "Cipher/algorithms/checksum/adler.js"

  Scenario Outline: The licence decides what the source may be used for
    Given an entry with licence "<licence>" and redistribution "<redistribution>"
    When the catalogue is loaded
    Then its SourceUse is <use>, its OutputLicence is "<output>" and Redistributable is <redistributable>

    Examples:
      | licence                     | redistribution  | use           | output                      | redistributable |
      | LGPL-3.0-or-later           | notice-required | Translate     | LGPL-3.0-or-later           | true            |
      | MIT OR GPL-3.0-only         | allowed         | Translate     | MIT OR GPL-3.0-only         | true            |
      | GPL-3.0-only                | notice-required | Translate     | GPL-3.0-or-later            | true            |
      | MIT AND GPL-3.0-only        | notice-required | Translate     | GPL-3.0-or-later            | true            |
      | GPL-2.0-only                | blocked         | ReferenceOnly | GPL-2.0-only                | false           |
      | LicenseRef-NoRedistribution | blocked         | None          | LicenseRef-NoRedistribution | false           |

  @EndToEnd
  Scenario: A reference-only source that is not blocked is refused
    Given the catalogue directory "tests/fixtures/catalog/model/reference-not-blocked" where checksum.adler32 has licence "GPL-2.0-only" and redistribution "notice-required"
    When "polypiler-tooling catalog check --catalog tests/fixtures/catalog/model/reference-not-blocked" runs
    Then the exit code is 1
    And stderr contains "PLY0900: catalogue entry 'checksum.adler32' violates rule 'use-requires-blocked'"

  Scenario Outline: Algorithm IDs follow the grammar
    When "<text>" is parsed as an AlgorithmId
    Then the result is <result>

    Examples:
      | text                                           | result   |
      | checksum.adler32                               | accepted |
      | file-formats.images.raster.windows-bmp.reader  | accepted |
      | a.b.c.d.e.f.g.h                                | accepted |
      | adler32                                        | rejected |
      | a.b.c.d.e.f.g.h.i                              | rejected |
      | Checksum.Adler32                               | rejected |
      | checksum..adler32                              | rejected |
      | checksum.32adler                               | rejected |

  Scenario: An index of another schema version is not loaded
    Given the catalogue directory "tests/fixtures/catalog/model/schema-2" whose index has schemaVersion 2
    When it is loaded
    Then Catalog is null and the only problem has rule "index-format"

  Scenario: A pinned source resolves into the corpus workspace
    Given the good catalogue inside a tree whose "tooling/corpus/corpus.yaml" lists "Hawkynt/Hawkynt.github.io" and not "Hawkynt/Polypiler"
    When the sources of "demo.arithmetic.sum32" and "checksum.adler32" are resolved
    Then the first is "tests/fixtures/catalog/model/src/sum32.cs" under the tree root
    And the second is "corpus/upstream/Hawkynt/Hawkynt.github.io@b3a8a8e92cbca83475986391c3cac56f0b185d29/Cipher/algorithms/checksum/adler.js" under the tree root, or null when that file is absent
