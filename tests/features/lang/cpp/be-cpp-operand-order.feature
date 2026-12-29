@EndToEnd @Layer.native
Feature: The operands of a C++ expression are evaluated in the order of the source
  C++ leaves the order of the arguments of a call open, and g++ evaluates them right to left (#3262).

  Scenario Outline: Operands with an effect give what node gives
    Given a JavaScript class that counts its calls and returns "<expression>"
    When it is translated to C++ and compiled with g++
    Then the program prints "<result>", as node 22 does

    Examples:
      | expression                                             | result |
      | weigh(this.next(), this.next())                        | 12     |
      | this.next() - this.next()                              | -1     |
      | weigh(this.at, this.next())                            | 1      |
      | this.next() > 5 \|\| this.next() < this.next() ? 1 : 0 | 1      |

  Scenario: Operands without an effect are written as before
    Given a JavaScript class that counts its calls and returns "weigh(this.at, this.at + 1)"
    When it is translated to C++
    Then the source holds no held operand
