@EndToEnd @Layer.visualbasic
Feature: cipher kat checks translations to Visual Basic .NET
  polypiler-tooling cipher kat writes a test project around a translated Visual Basic .NET library and
  the recorded vectors, runs dotnet test and counts a vector as passed only where the translation gave
  its bytes.

  Scenario: A translation that is right passes every vector
    Given the stand-in Visual Basic .NET translation of "checksum/xorsum.js"
    When cipher kat checks it against the vectors of "goldens"
    Then 3 vectors pass and none fails

  Scenario: What is wrong fails with its reason
    Given the stand-in Visual Basic .NET translation of "checksum/xorsum.js"
    When cipher kat checks it against the vectors of "altered"
    Then 0 vectors pass and these fail:
      | failure                                                                                     |
      | XorSum-0 #1: first differing byte at 0: expected 0x01, got 0x00 (1 bytes expected, 1 given) |
      | XorSum-0 #2: Explode threw Exception: boom                                                  |
      | XorSum-0 #3: the translation of XorSumInstance has no property 'rounds' to set              |
      | XorSum-9 #1: the translation registers no algorithm named 'XorSum-9'                        |

  Scenario: A translation that does not compile is not run
    Given the stand-in Visual Basic .NET translation of "checksum/xorsum.js"
    And a function of the module that names the undeclared "missing"
    When cipher kat checks it against the vectors of "goldens"
    Then the build failed with "BC30451"
