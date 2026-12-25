@EndToEnd @Layer.native
Feature: C++ backend: writes, random numbers and the clocks of the host
  C++ has a random source, an engine and two clocks in its library (ADR 0010). What they give differs from
  run to run, so the program that calls them checks the range, the length and the order.

  Scenario Outline: A program draws, fills and measures
    Given the JavaScript functions that draw a number, fill bytes and read the clock
    When they are translated to C++ for "<profile>"
    Then the program g++ builds of them finds 10000 draws in [0, 1), 16 fresh bytes and a clock that does not go back

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: console.log of JavaScript is a line of standard output
    Given the JavaScript program
      """
      export function main() { console.log("drawn " + (Math.random() < 1)); }
      """
    When it is translated to C++ for "cpp/cpp20" and run
    Then it wrote "drawn true\n" to standard output and "" to standard error

  Scenario: The files stay refused by name
    Given a module that tests whether a file exists
    When it is checked for C++
    Then it is refused with PLY1450 and "host operation 'HostExists'"
