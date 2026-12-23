@Layer.core
Feature: Lift a Linux x86-64 scalar ELF executable

  Scenario: Recover the entry bridge and direct call chain
    Given the pinned scalar ELF64 executable
    When the ELF export "polypiler_run" is translated to C#
    Then the compiled recovered C# returns 42

  Scenario: Process startup is outside the scalar function contract
    Given the pinned scalar ELF64 executable
    When the ELF export "_start" is translated to C#
    Then translation reports PLY4091 and writes no C# file
