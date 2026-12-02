@Layer.core
Feature: Read DOS COM into a binary image

  Scenario: The COM origin witness maps at PSP plus 0100h
    Given the pinned ORIGIN.COM and an explicit COM manifest with loadAddress 0x1100
    When ImageBuilder reads that COM manifest
    Then the image has the original bytes in a writable executable section at 0x1100
    And its entry is 0x1100

  Scenario: An MZ signature at the DOS header threshold is refused as COM
    Given the pinned 26-byte MZ input and an explicit COM manifest with loadAddress 0x1100
    When ImageBuilder reads that COM manifest
    Then it reports PLY3646 and produces no image
