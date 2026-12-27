@Layer.native @EndToEnd
Feature: C++ backend: arrays that are shared or null
  An array of the IR is a reference (#3206, #3209): two variables may name one, and a variable may name
  none. C++ holds an array by value where it has one name at a time and in a std::shared_ptr elsewhere.

  Scenario Outline: Shared and null arrays behave as in node
    Given the JavaScript functions over shared and null arrays
    When they are translated to C++ for "<profile>"
    Then the program g++ builds of them prints what node gave

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The registry of a Cipher file is filled
    Given the Cipher file "algorithms/checksum/xorsum.js" of the small corpus
    When it is translated to C++ for "cpp/cpp20"
    Then the program g++ builds of it finds 2 algorithms and the check sum 7 of 1, 2 and 4

  Scenario: An element of a null array ends in an exception
    Given the JavaScript functions over shared and null arrays
    When they are translated to C++ for "cpp/cpp20"
    Then reading an element of null throws "null reference"
