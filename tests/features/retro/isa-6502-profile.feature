@Layer.core
Feature: MOS 6502 image loading under a machine profile

  A file of 6502 bytes says nothing about where it loads, where execution starts or which addresses
  are RAM, ROM or hardware (#1024). A machine profile states them, and three loaders turn bytes and a
  profile into an addressed image: a raw binary at the profile's load address, a PRG at its header's,
  and a ca65 listing at the addresses its hex columns give. The fixtures of tests/fixtures/retro/mos6502
  are the output of cc65 2.18; an address no segment covers has no byte, never a zero.

  Scenario: A raw binary is placed at the profile's load address
    Given the 14-byte file "sum8.bin" and the profile "sum8.machine.json" with loadAddress "$C000" and entry "$C000"
    When the raw image loader runs
    Then the image has one segment from 0xC000 to 0xC00D
    And image[0xC000] is 0xA9 and image[0xC00D] is 0x60
    And image[0xC00E] has no byte

  Scenario: A PRG header supplies the load address
    Given the 16-byte file "sum8.prg" starting with the bytes 00 C0 and a profile without loadAddress
    When the PRG image loader runs
    Then the image has one segment from 0xC000 to 0xC00D

  Scenario: A ca65 listing yields the same image as the binary
    Given the listing "sum8.lst" produced by the cc65 toolchain from "sum8.s"
    When the listing loader runs with the profile "sum8.machine.json"
    Then the image bytes from 0xC000 to 0xC00D equal the bytes of "sum8.bin"
    And the source map of address 0xC004 has the text "adc ($fb),y"

  Scenario: A profile without entry points is refused
    Given the file "sum8.bin" and a profile whose entryPoints list is empty
    When the raw image loader runs
    Then the loader reports PLY3400 with "entryPoints must not be empty"
    And no image is returned

  Scenario: An image that leaves the address space is refused
    Given a 32-byte raw file and a profile with loadAddress "$FFF0"
    When the raw image loader runs
    Then the loader reports PLY3402 with "image end $1000F lies outside the 16-bit address space"

  Scenario: A PRG header that contradicts the profile is refused
    Given the file "sum8.prg" and a profile with loadAddress "$0801"
    When the PRG image loader runs
    Then the loader reports PLY3401 with "PRG load address $C000 differs from profile load address $0801"
