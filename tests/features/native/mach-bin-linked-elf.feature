@Layer.native @EndToEnd
Feature: Emit linked Linux ELF executables

  Scenario Outline: The generated executable runs and has the requested format
    Given the pinned NativeSample.cs
    When it is translated to <profile>
    Then the Linux process exits 42 without output
    And Polypiler and LLVM identify an executable entry in the expected architecture

    Examples:
      | profile      |
      | linux-i386   |
      | linux-x86_64 |

  Scenario: An entry with an argument produces a diagnostic
    Given a C# kernel whose Run takes an int argument
    When it is translated to linux-x86_64
    Then translation reports PLY4080 and writes no executable

  Scenario Outline: Linux observes the low byte of the Int32 result
    Given a C# kernel whose Run returns <int32>
    When it is translated to linux-x86_64
    Then the Linux process exits <observed> without output

    Examples:
      | int32 | observed |
      | 0     | 0        |
      | 255   | 255      |
      | 256   | 0        |
      | -1    | 255      |
