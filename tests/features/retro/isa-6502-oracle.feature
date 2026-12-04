@Layer.pyperl
Feature: MOS 6502 emulator oracle

  py65 (tooling/toolchains.lock key "py65": a Python with the py65 package) runs 6502 routines from the
  initial state of a machine vector file and reports their observable trace (#1023). Registers and
  flags carry the names of spec/machine/mos6502.yaml. Without py65 at its pinned version every scenario
  is inconclusive, and fails with PLY0021 where POLYPILER_REQUIRE_TOOLCHAINS is 1.

  Scenario: The checksum routine returns the expected trace
    Given the machine vector file "sum8.mvec.json" with the vector "four-bytes" and the image "sum8.bin" loaded at 0xC000 with entry 0xC000
    When the py65 oracle runs it
    Then the outcome is Returned
    And the final registers are A = 0x05, Y = 0x04 and SP = 0xFF and the flags Z and C are true
    And the observed memory at 0x00FE is "05"
    And the memory-write events are exactly one write of "05" to 0x00FE
    And the trace's cycle count is 72

  Scenario: An external routine is recorded as an external call, not executed
    Given the image "A9 41 20 D2 FF 60" at 0xC000 and the platform profile "c64", whose external "CHROUT" at 0xFFD2 reads A
    When the py65 oracle runs it
    Then the events are an external call of "CHROUT" with the argument 0x41 followed by the return
    And the outcome is Returned

  Scenario: A routine that does not return ends as a budget violation
    Given the image "4C 00 C0" at 0xC000 and a vector file with limits.maxCycles 1000
    When the py65 oracle runs it
    Then the outcome is BudgetExceeded
    And comparing it with an expectation of outcome "returned" reports PLY4031 with "outcome"

  Scenario: An undocumented opcode ends in a trap
    Given the image "02" at 0xC000
    When the py65 oracle runs it
    Then the outcome is Trapped with a trap event of kind "undefined-instruction" at 0xC000

  Scenario: A difference is reported by the shared comparer
    Given the vector "four-bytes" with the expected register A = 0x06
    When the oracle's trace is compared with the expectation
    Then the diagnostic PLY4031 is reported with "register A expected 0x6, actual 0x5"

  Scenario: A vector without room for the return address is refused
    Given a vector whose initial register SP is 0x00
    When the py65 oracle runs it
    Then the diagnostic PLY3450 is reported with "stack pointer leaves no room for the return address"
