@Layer.native
Feature: Observe Linux x86-64 user-mode snippet state

  @ExternalInterop
  Scenario: Native and emulated register writes agree
    Given the pinned x64 long-mode integer snippet and its hand-derived vector
    When QEMU runs the unmodified snippet through the isolated oracle
    Then the projected GPR and modeled flag trace equals the native observation

  @ExternalInterop
  Scenario: A process that produces no capture cannot supply a trace
    Given the pinned UD2 snippet
    When QEMU runs the unmodified snippet through the isolated oracle
    Then the snippet oracle reports PLY0050 and publishes no returned trace

  Scenario: Refuse an ABI call vector before running a tool
    Given a call-shaped vector presented to the snippet oracle
    When the snippet request is validated without tools
    Then the snippet oracle reports PLY0050 and publishes no returned trace
