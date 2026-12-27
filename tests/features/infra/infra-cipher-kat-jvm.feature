@EndToEnd @Layer.jvm
Feature: cipher kat checks translations to JVM bytecode
  polypiler-tooling cipher kat writes a driver and the recorded vectors beside a translated jar, runs
  them on the JDK and counts a vector as passed only where the translation gave its bytes.

  Scenario: A translation that is right passes every vector
    Given the stand-in JVM translation of "checksum/xorsum.js"
    When cipher kat checks it against the vectors of "goldens"
    Then 3 vectors pass and none fails

  Scenario: What is wrong fails with its reason
    Given the stand-in JVM translation of "checksum/xorsum.js"
    When cipher kat checks it against the vectors of "altered"
    Then 0 vectors pass and these fail:
      | failure                                                                                     |
      | XorSum-0 #1: first differing byte at 0: expected 0x01, got 0x00 (1 bytes expected, 1 given) |
      | XorSum-0 #2: the translation threw java.lang.RuntimeException: boom                         |
      | XorSum-0 #3: the translation of XorSumInstance has no property 'rounds' to set              |
      | XorSum-9 #1: the translation registers no algorithm named 'XorSum-9'                        |

  Scenario: A class the verifier rejects is not run
    Given the stand-in JVM translation of "checksum/xorsum.js"
    And a class "Broken" in the jar that returns a reference as an int
    When cipher kat checks it against the vectors of "goldens"
    Then the build failed with "java.lang.VerifyError: Bad type on operand stack"

  Scenario: The overload that takes the recorded value is called
    Given the stand-in JVM translation of "checksum/xorsum.js"
    And an instance in the jar that has a method per kind of value
    When cipher kat checks it against the vectors of "jvm-overloads"
    Then 9 vectors pass and these fail:
      | failure                                                                                 |
      | Overloads #10: a recorded value of the kind 'bytes' cannot be given as java.lang.String |
