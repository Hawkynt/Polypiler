@EndToEnd @Layer.go
Feature: Go backend: the process, the clock and random numbers of the host
  Go's standard library has a function for each operation of the process, the clock and random numbers (ADR 0010).
  What a program did is what the test that started it sees: its streams, its exit status, its environment, its clock.

  Scenario Outline: A program writes to both streams and ends with its status
    Given a program that writes "out" to standard output, "err" to standard error and exits with 3 in a try whose finally writes "late"
    When it is translated to Go for "<profile>" and run
    Then it wrote "out" to standard output and "err" to standard error
    And its exit status is 3

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: console.log of JavaScript is a line of standard output
    Given the JavaScript program
      """
      export function main() { console.log("drawn " + (Math.random() < 1)); }
      """
    When it is translated to Go for "go1.27" and run
    Then it wrote "drawn true\n" to standard output and "" to standard error
    And its exit status is 0

  Scenario: The files stay refused
    Given a module that tests whether a file exists
    When it is checked for Go
    Then it is refused with PLY2151 and "host operation 'HostExists' cannot be expressed in profile 'go1.27': it has no file system"
