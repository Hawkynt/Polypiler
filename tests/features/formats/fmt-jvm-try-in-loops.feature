@EndToEnd @Layer.jvm
Feature: Loops with exception handlers from JVM bytecode

  Scenario: A loop whose handler falls through gives what java gives
    Given a Java method that adds 10 / (i - 2) for each i below n and 1000 where the division throws
    When its class is read and run for n from 0 to 8
    Then every result is the one java gives

  Scenario: An exception behind the try is not caught by its handler
    Given a Java method whose loop divides by zero behind a try that catches ArithmeticException
    When its class is read and run for n from 0 to 8
    Then every result is the one java gives
    And the method throws for n = 8
