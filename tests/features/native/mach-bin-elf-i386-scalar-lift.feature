@Layer.core
Feature: Lift a Linux i386 scalar ELF executable

  Scenario: Recover a writer executable with two cdecl arguments
    Given the linked Linux i386 NativeSample with a sized polypiler_run symbol
    When polypiler_run is translated from ELF to C#
    Then the compiled recovered entry and the native process both yield 42

  Scenario: Preserve the full signed result of wrapping addition
    Given a linked cdecl fixture that reports the four return bytes
    When its scalar function is lifted and run with the recorded inputs
    Then the native and recovered Int32 values agree exactly

  Scenario: Refuse stack or symbol bounds outside the admitted profile
    Given an ELF32 cdecl fixture with an undefined outgoing argument or an invalid symbol range
    When its entry is translated from ELF to C#
    Then the diagnostic names the native address and no source or success manifest is written
