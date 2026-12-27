@EndToEnd @Layer.native
Feature: A statement inside an expression runs where it stands in C++
  An assignment that is a value, a step or a spread that does not run first in its statement is the call of a lambda (#3241).

  Scenario Outline: An assignment that is a value gives what node gives
    Given a JavaScript function of x that returns "<expression>"
    When it is translated to C++ and compiled with g++
    Then the program prints "<result>" for x = 3, as node 22 does

    Examples:
      | expression                         | result |
      | x * 100 + (x = 7) * 10 + x         | 377    |
      | x > 2 && (y = x * 2) > 5 ? y : -y  | 6      |
      | x > 2 \|\| (y = x * 2) > 5 ? y : -y | 1      |

  Scenario: An assignment that runs first needs no lambda
    Given a JavaScript function of x that returns "(x = 7) * 10 + x"
    When it is translated to C++
    Then the source holds no lambda
