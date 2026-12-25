@Layer.native @EndToEnd
Feature: A C++ parameter keeps what it was passed
  C++ passes a string and an array by reference (#3226). The function called may give the place they were
  read from another value, or let go the object or the list that holds the place.

  Scenario Outline: A function replaces what its argument was read from
    Given the JavaScript functions that replace what they were passed
    When they are translated to C++ and compiled with g++
    Then "<function>" gives <value>

    Examples:
      | function | value |
      | field    | 3     |
      | object   | 41    |
      | array    | 11    |
      | element  | 45    |

  Scenario: A function that replaces nothing is passed a reference
    Given the JavaScript functions that replace what they were passed
    When they are translated to C++
    Then the header declares "look(const std::string& read)"
