@Layer.native @EndToEnd
Feature: PE/COFF reader

  Scenario Outline: A built image reads back as llvm-readobj describes it
    Given the PE calls fixture built for "<machine>"
    When the PE reader opens the fixture
    Then the "<isa>" image in "<mode>" mode agrees with llvm-readobj

    Examples:
      | machine | isa | mode        |
      | x86     | x86 | protected32 |
      | x64     | x64 | long64      |

  Scenario: A managed assembly points to the MSIL frontend
    Given a managed test assembly
    When the PE reader opens the fixture
    Then PE reading fails with PLY4065 mentioning "managed assembly"

  Scenario: A PE header beyond the end of the file is refused
    Given the corrupt PE fixture "out-of-file-signature.exe"
    When the PE reader opens the fixture
    Then PE reading fails with PLY4064 mentioning "PE signature"

  Scenario: A zero-size base relocation block is corrupt
    Given the corrupt PE fixture "zero-size-base-relocation.exe"
    When the PE reader opens the fixture
    Then PE reading fails with PLY4066 mentioning "base relocation"
