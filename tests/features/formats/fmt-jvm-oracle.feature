@Layer.jvm @EndToEnd
Feature: JVM oracle runner

  Scenario: The JVM result for Adler-32 equals the published check value
    Given the class built from "Adler32.java" by jdk with release 21
    When the JVM oracle evaluates "fixtures.Adler32.compute" with the bytes 61 62 63
    Then the output image is "27014d02", the little-endian bytes of the i32 0x024D0127

  Scenario: An escaping exception is recorded by class
    Given the class built from "Throws.java" by jdk with release 21
    When the JVM oracle evaluates "fixtures.Throws.div" with 1 and 0
    Then the trap line is "!divide-by-zero java.lang.ArithmeticException"

  Scenario: The verifier accepts a javac-built class
    Given the class built from "Adler32.java" by jdk with release 17
    When it is loaded under full verification
    Then the report is accepted

  Scenario: The verifier rejects a stack underflow
    Given the class file "corrupt/bad-stack.hex"
    When it is loaded under full verification
    Then diagnostic PLY3192 carries the error class "java.lang.VerifyError"

  Scenario: An unsupported signature is refused
    Given a fixture method "static int f(String s)"
    When the JVM oracle evaluates it
    Then diagnostic PLY3191 names parameter 0 and the descriptor "Ljava/lang/String;"
    And no result line is produced
