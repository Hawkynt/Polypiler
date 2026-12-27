@EndToEnd @Layer.native
Feature: cipher kat runs a translation to C++ by polypiler
  The driver of polypiler-tooling cipher kat reaches what polypiler writes: a bigint of JavaScript is the
  integer of any size a translation brings along, and a method named as the setter of a property has a
  second name. The answers are those of node.

  Scenario: Integers of any size reach the translation
    Given the C++ translation of "random/modpow.js" by polypiler
    When cipher kat checks it against the vectors of "goldens"
    Then every vector passes: 5

  Scenario: A number is no bigint
    Given the C++ translation of "random/modpow.js" by polypiler
    When cipher kat checks it against the vectors of "refused"
    Then no vector passes and these fail:
      | failure                                                                               |
      | ModPow #1: a recorded value of the kind 'number' cannot be given as modpow::PlyBigInt |
      | ModPow #2: a recorded value of the kind 'null' cannot be given as modpow::PlyBigInt   |

  Scenario: A method named as the setter of a property is called
    Given the C++ translation of "modes/keyed.js" by polypiler
    When cipher kat checks it against the vectors of "goldens"
    Then every vector passes: 3
