@EndToEnd @Layer.jvm
Feature: The process, the clock and random numbers of the host on the JVM
  The host operations (ADR 0010, #2937) a translated program asks the JVM for.

  Scenario: A program writes to both streams and ends with its status
    Given a program that writes "out" to standard output, "err" to standard error and exits with 3
    When it is translated to JVM bytecode and run by java
    Then it wrote "out" to standard output and "err" to standard error
    And its exit status is 3

  Scenario: console.log of JavaScript is a line of standard output
    Given the JavaScript program
      """
      export function main() { console.log("drawn " + (Math.random() < 1)); }
      """
    When it is translated to JVM bytecode and run by java
    Then it wrote "drawn true\n" to standard output and "" to standard error
    And its exit status is 0

  Scenario: The files stay refused
    Given a module that tests whether a file exists
    When it is checked for the JVM
    Then it is refused with PLY3150 and "host operation 'HostExists'"
