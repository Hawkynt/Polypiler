@Layer.native
Feature: x86 emulator oracle

  @ExternalInterop
  Scenario: A register load is captured
    Given the x86 oracle fixture "self-test/load-eax"
    When the x86 oracle runs it
    Then the trace has eax = 0x12345678 and the outcome returned
    And every trace equals the fixture's hand-derived expectation

  @ExternalInterop
  Scenario: Flags are set before and captured after the snippet
    Given the x86 oracle fixture "self-test/adc"
    When the x86 oracle runs it
    Then the trace has eax = 0x0, cf = 1 and zf = 1
    And every trace equals the fixture's hand-derived expectation

  @ExternalInterop
  Scenario: Memory is placed at the vector's address and captured afterwards
    Given the x86 oracle fixture "self-test/store-byte"
    When the x86 oracle runs it
    Then the trace has the bytes 4D00 at 0x20000
    And every trace equals the fixture's hand-derived expectation

  @ExternalInterop
  Scenario Outline: A trap is reported with its kind
    Given the x86 oracle fixture "self-test/<fixture>"
    When the x86 oracle runs it
    Then the outcome is trapped with kind "<kind>"
    And every trace equals the fixture's hand-derived expectation

    Examples:
      | fixture     | kind                  |
      | ud2         | undefined-instruction |
      | divide-zero | divide-error          |
      | store-null  | access-fault          |
      | int3        | breakpoint            |
      | out-port    | access-fault          |
      | hlt         | access-fault          |

  @ExternalInterop
  Scenario Outline: A routine is called under its convention
    Given the x86 oracle fixture "abi/<fixture>"
    When the x86 oracle runs it
    Then the trace has eax = <eax> and the stack pointer change 0x0
    And every trace equals the fixture's hand-derived expectation

    Examples:
      | fixture       | eax |
      | add2-cdecl    | 0x1 |
      | add2-stdcall  | 0x1 |
      | add2-fastcall | 0x1 |
      | add3-fastcall | 0x6 |

  @ExternalInterop
  Scenario: An external call is logged with its arguments and returns its scripted result
    Given the x86 oracle fixture "abi/call-ext"
    When the x86 oracle runs it
    Then the trace calls "ext1" with 0x7 and has eax = 0x9
    And every trace equals the fixture's hand-derived expectation

  @ExternalInterop
  Scenario Outline: The snippet and call shapes, the flag boundaries and the stack pointer agree with their derivation
    Given the x86 oracle fixture "<fixture>"
    When the x86 oracle runs it
    Then every trace equals the fixture's hand-derived expectation

    Examples:
      | fixture        |
      | self-test/add  |
      | self-test/stc  |
      | self-test/nop  |
      | self-test/push |

  @ExternalInterop
  Scenario: A range of 65536 bytes is captured completely
    Given the x86 oracle fixture "self-test/nop" observing 65536 bytes at 0x30000 that start as a counting pattern
    When the x86 oracle runs it
    Then the trace has the 65536 bytes of the counting pattern at 0x30000

  @ExternalInterop
  Scenario: Native and emulated runs agree
    Given the x86 oracle fixture "self-test/adc"
    When the x86 oracle runs it with the native cross-check
    Then every trace equals the fixture's hand-derived expectation

  @ExternalInterop
  Scenario: A fixture that does not assemble is an oracle failure with the assembler's message
    Given the x86 oracle fixture "invalid/syntax-error"
    When the x86 oracle runs it
    Then the oracle reports PLY0050 mentioning "harness.s" and produces no trace

  @ExternalInterop
  Scenario: A routine that never returns hits the time limit
    Given the x86 oracle fixture "invalid/endless"
    When the x86 oracle runs it with a time limit of 2 seconds
    Then the oracle reports PLY0050 mentioning "TimedOut" and produces no trace

  Scenario: A host without the emulator reports the missing toolchain
    Given the x86 oracle fixture "self-test/load-eax"
    When the x86 oracle runs it on a host without "qemu-i386"
    Then the oracle reports PLY0050 mentioning "qemu-i386" and produces no trace

  Scenario Outline: A projection the oracle cannot observe is refused
    Given a fixture whose projection observes <what>
    When the x86 oracle is asked for vectors without tools
    Then the oracle reports PLY3730 mentioning "<text>" and produces no trace

    Examples:
      | what                     | text                     |
      | the event kind "device"  | the event kind 'device'  |
      | the register "eip"       | the register 'eip'       |
      | cycles                   | cycles                   |

  Scenario Outline: Memory outside what the harness maps is refused
    Given a fixture whose vector places 1 byte at <address>
    When the x86 oracle is asked for vectors without tools
    Then the oracle reports PLY3731 mentioning "<text>" and produces no trace

    Examples:
      | address    | text                        |
      | 0xF000     | the lowest address          |
      | 0x7E000000 | the harness occupies        |

  Scenario: A fixture without vectors starts no process
    Given a fixture without vectors
    When the x86 oracle is asked for vectors without tools
    Then the oracle reports nothing and produces no trace
