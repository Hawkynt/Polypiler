@EndToEnd @Layer.jvm
Feature: One JVM runs the harnesses of many tests

  Scenario: Two harnesses with the same class name do not see each other
    Given a JVM worker
    When it runs a harness that prints "first" and counts its runs in a static field
    And it runs a harness that prints "second" and counts its runs in a static field
    Then the outputs are "first 1" and "second 1"
    And both ran in the same process

  Scenario: A class the verifier refuses fails its own harness only
    Given a JVM worker
    When it runs a harness that calls a method returning an int as a reference
    And it runs a harness that prints "second" and counts its runs in a static field
    Then the first harness fails with "java.lang.VerifyError"
    And the output of the second is "second 1"

  Scenario: The harness and the listing of a scenario come from the pinned JDK
    Given the pinned JDK on the path
    When a scenario runs a harness that prints the version of its JVM
    And a scenario lists that harness
    Then the version is the one the lock pins
    And the listing declares its main method
