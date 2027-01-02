@EndToEnd @Layer.rust
Feature: Rust holds a value whose kind is known when the program runs
  A value of the dynamic type is a PlyVariant, an enum of the kinds the module uses; a kind is tested with matches! and
  what a value holds is read through a method that gives an Option.

  Scenario Outline: A name is compared with whatever the caller passes
    Given the JavaScript function "find(v)" that gives 1 where v is the string "a", 2 where it is the number 2.5 and 0 otherwise
    When it is translated to Rust and called with "<value>"
    Then it gives <result>, as node does

    Examples:
      | value     | result |
      | a         | 1      |
      | 2.5       | 2      |
      | null      | 0      |
      | undefined | 0      |

  Scenario: A kind that is not written is refused by name
    Given a module that makes a variant of the tag Map
    When it is translated to Rust
    Then it is refused with PLY1550 naming the tag Map
