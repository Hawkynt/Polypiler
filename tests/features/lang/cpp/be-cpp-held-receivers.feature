@Layer.native @EndToEnd
Feature: A C++ call holds the object it is made on
  C++ calls a method through the pointer a field, a global, an element or a captured variable holds
  (#3297). The method may give that place another object, and its own object must outlive the call.

  Scenario Outline: A method replaces what it was called through
    Given the JavaScript methods that replace what they were called through
    When they are translated to C++ and compiled with g++
    Then "<function>" gives <value>

    Examples:
      | function | value |
      | field    | 72    |
      | element  | 83    |
      | global   | 94    |
      | captured | 61    |
      | closure  | 55    |

  Scenario: A method that replaces nothing is called through the place itself
    Given the JavaScript methods that replace what they were called through
    When they are translated to C++
    Then the source contains "ply_nonnull(this->tree)->look()"
