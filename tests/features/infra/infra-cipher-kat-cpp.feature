@EndToEnd @Layer.native
Feature: cipher kat checks translations to C++
  polypiler-tooling cipher kat writes a driver and the recorded vectors beside a translation to C++,
  builds them with g++ and counts a vector as passed only where the translation gave its bytes.

  Scenario: A translation that is right passes every vector
    Given the stand-in C++ translation of "checksum/xorsum.js"
    When cipher kat checks it against the vectors of "goldens"
    Then 3 vectors pass and none fails

  Scenario: What is wrong fails with its reason
    Given the stand-in C++ translation of "checksum/xorsum.js"
    When cipher kat checks it against the vectors of "altered"
    Then 0 vectors pass and these fail:
      | failure                                                                                     |
      | XorSum-0 #1: first differing byte at 0: expected 0x01, got 0x00 (1 bytes expected, 1 given) |
      | XorSum-0 #2: the translation threw std::runtime_error: boom                                 |
      | XorSum-0 #3: the translation of XorSumInstance has no property 'rounds' to set              |
      | XorSum-9 #1: the translation registers no algorithm named 'XorSum-9'                        |

  Scenario: A translation that does not compile is not run
    Given the stand-in C++ translation of "checksum/xorsum.js"
    And a line of the translation that names the undeclared "missing"
    When cipher kat checks it against the vectors of "goldens"
    Then the build failed with "'missing' was not declared in this scope"

  Scenario: A class named as a member does not hide the member
    Given the stand-in C++ translation of "checksum/xorsum.js"
    And a class "SetKey" in the translation
    When cipher kat checks it against the vectors of "goldens"
    Then 3 vectors pass and none fails

  Scenario: A class is no property of the instance
    Given the stand-in C++ translation of "checksum/xorsum.js"
    And a class "Rounds" in the translation
    When cipher kat checks it against the vectors of "altered"
    Then the vector "XorSum-0 #3" fails with "the translation of XorSumInstance has no property 'rounds' to set"
