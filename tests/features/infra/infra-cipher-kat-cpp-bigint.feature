@EndToEnd @Layer.native
Feature: cipher kat gives a recorded bigint to a translation to C++
  A translation declares the bigint of JavaScript as the integer of any size it brings along. The
  driver of polypiler-tooling cipher kat gives it a recorded one, and no other kind of value.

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
