@Layer.core
Feature: Decode the 8086 DOS exit instructions

  Scenario: Decode a DOS process exit sequence
    Given the pinned five-byte DOS exit program at 0100:0100
    When its first and second instructions are decoded
    Then the instructions are "mov ax,0x4c2a" and "int byte 0x21"
    And their lengths are 3 and 2 bytes

  Scenario: Refuse the incomplete exit interrupt
    Given the single byte CD at 0100:0100
    When an instruction there is decoded
    Then decoding reports "PLY3603" with one byte read
