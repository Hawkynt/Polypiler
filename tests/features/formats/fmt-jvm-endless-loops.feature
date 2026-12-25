@EndToEnd @Layer.jvm
Feature: Endless loops on the JVM

  Scenario: A method that ends with a loop without a condition runs
    Given a module whose function adds n, n + 1, n + 2 in a loop without a condition until the sum is over 100
    When it is translated to JVM bytecode and run by java
    Then java prints what the interpreter gives

  Scenario: A loop with a condition keeps its test
    Given a module whose function adds n, n + 1, n + 2 in a loop while the sum is at most 100
    When it is translated to JVM bytecode and run by java
    Then java prints what the interpreter gives
    And its loop tests the condition
