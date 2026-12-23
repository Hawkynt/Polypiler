@Layer.core
Feature: Catalogue selectors and target names

  A user takes the catalogue at two grains (#601): a whole namespace or one algorithm, named by a selector
  (id, id.*, id.** or *). One published rule turns a catalogue ID into the namespace, module or unit name a
  target language expects, and catalog build refuses a catalogue in which two entries would get one name or an
  ID is also a namespace. The catalogue of tests/fixtures/catalog/naming holds seven entries; collision/ and
  shadow/ hold one more spec document each, laid over that catalogue's documents.

  Scenario Outline: A selector picks a namespace or a single algorithm
    Given the catalogue "tests/fixtures/catalog/naming/catalog"
    When the selector "<selector>" is resolved
    Then the selection kind is <kind> and it contains <count> entries
    And its namespace is "<namespace>"

    Examples:
      | selector                                       | kind            | count | namespace                                 |
      | file-formats.images.raster.windows-bmp.reader  | SingleAlgorithm | 1     | file-formats.images.raster.windows-bmp    |
      | file-formats.images                            | Namespace       | 3     | file-formats.images.raster                |
      | checksum.*                                     | Namespace       | 2     | checksum                                  |
      | file-formats.images.raster.windows-bmp.*       | Namespace       | 2     | file-formats.images.raster.windows-bmp    |
      | color.**                                       | Namespace       | 2     | color.dithering                           |
      | *                                              | Namespace       | 7     |                                           |

  Scenario Outline: A catalogue ID maps to the target's namespace
    When "file-formats.images.raster.windows-bmp.reader" is mapped for "<language>"
    Then the rendered name is "<name>"

    Examples:
      | language | name                                                         |
      | csharp   | Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader          |
      | perl     | Hawkynt::FileFormats::Images::Raster::WindowsBmp::Reader     |
      | rust     | hawkynt::file_formats::images::raster::windows_bmp::reader   |
      | python   | hawkynt.file_formats.images.raster.windows_bmp.reader        |
      | java     | hawkynt.fileformats.images.raster.windowsbmp.reader          |

  @EndToEnd
  Scenario: A selector that matches nothing is an error
    Given the catalogue "tests/fixtures/catalog/naming/catalog"
    When "polypiler-tooling catalog list --select audio.codecs" runs
    Then the exit code is 1
    And stderr contains "PLY0901: selector 'audio.codecs' matches no catalogue entry"

  @EndToEnd
  Scenario: Two entries that collapse to one target name are refused at build time
    Given the catalogue "tests/fixtures/catalog/naming/collision" with the entries "color.dithering.bayer-8x8" and "color.dithering.bayer8x8"
    When "polypiler-tooling catalog build" runs
    Then the exit code is 1
    And stderr contains "PLY0908: 'color.dithering.bayer-8x8' and 'color.dithering.bayer8x8' both map to 'Hawkynt.Color.Dithering.Bayer8x8' for csharp"

  @EndToEnd
  Scenario: An ID that is also a namespace is refused at build time
    Given the catalogue "tests/fixtures/catalog/naming/shadow" with the entries "checksum.crc32" and "checksum.crc32.table"
    When "polypiler-tooling catalog build" runs
    Then the exit code is 1
    And stderr contains "PLY0908: 'checksum.crc32' is both an algorithm and a namespace"

  @EndToEnd
  Scenario: The documents of the fixture build its committed index
    Given the catalogue "tests/fixtures/catalog/naming/catalog" built from its documents
    When "polypiler-tooling catalog build --check" runs
    Then the exit code is 0
