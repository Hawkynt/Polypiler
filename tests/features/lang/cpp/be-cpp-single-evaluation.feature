@EndToEnd @Layer.native
Feature: C++ evaluates an operand once
  A copy or a fill in C++ takes the two ends of a range, a flag test names the flag twice. An operand that
  is no name is evaluated once all the same. Each function returns how often it was evaluated, how many
  elements there are and the elements, as .NET 10 gives them.

  Scenario Outline: An operand with an effect has it once
    Given the C# functions that count the evaluations of an operand
    When they are translated to C++ for "<profile>"
    Then "<function>" gives <value>

    Examples:
      | function       | profile   | value  |
      | copy_of_made   | cpp/cpp17 | 13123  |
      | copy_of_held   | cpp/cpp20 | 139231 |
      | fill_of_view   | cpp/cpp17 | 13777  |
      | fill_of_array  | cpp/cpp20 | 13666  |
      | clear_of_array | cpp/cpp23 | 13000  |
      | text           | cpp/cpp20 | 13     |
      | flag           | cpp/cpp20 | 1      |

  Scenario: A named operand is written as before
    Given the C# functions that count the evaluations of an operand
    When they are translated to C++ for "cpp/cpp20"
    Then the function "fill_of_named" contains "std::fill(" and not "ply_fill"
