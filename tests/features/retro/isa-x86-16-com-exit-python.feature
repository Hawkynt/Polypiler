@Layer.pyperl
Feature: Recover a DOS COM process status to Python

  The exit status of a DOS COM process, recovered from its moves to AX and its INT 21h function 4Ch,
  is a Python function whose result the Python process exits with, as the DOS process does (#1651).

  @EndToEnd
  Scenario: The recovered status matches a native DOS process
    Given the pinned DOS exit COM and its manifest
    When the recovered module is emitted to Python and run
    Then the Python process exits with status 42
    And the process produces no output

  Scenario: Refuse an interrupt with no established service
    Given a COM file whose first instruction is CD 21
    When the process is recovered
    Then recovery reports "PLY3647" at PSP:0100h and produces no module
