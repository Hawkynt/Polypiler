@Layer.core
Feature: Read a DOS MZ executable without modifying its image bytes

  Scenario: Preserve a relocation from the native executable
    Given the pinned RELOC.EXE and a manifest loading its module at 0x1100
    When the MZ image is read
    Then its declared load module is exactly 19 bytes
    And the entry is 0x1100 and its recorded fixup is at 0x1103
    And the original word at the fixup is still 0x0000

  Scenario: Refuse a relocation whose second byte is beyond the body
    Given the same executable with its relocation offset changed to 18
    When the MZ image is read
    Then reading fails with "PLY3641" and produces no image
