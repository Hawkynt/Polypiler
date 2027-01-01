@EndToEnd @Layer.native
Feature: C++ takes a parameter passed by reference as a reference
  A parameter passed by ref or out is a reference, one passed by in a reference that only reads. The argument is the
  place itself, and what holds the place lives until the call returns.

  Scenario Outline: A position passed by reference is a reference
    Given the C# file that reads bytes with a position passed by ref
    When it is translated to C++ with "--profile <profile>"
    Then the C++ contains "std::int32_t& at"
    And "F" of it gives 221 for the bytes 1 and 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The array of an element is replaced during the call
    Given the C# file that replaces an array while a reference to its element is held
    When it is translated to C++ with "--profile cpp/cpp20"
    Then "F" of it gives 73 for the bytes 1 and 2

  Scenario Outline: Elements of a span passed by reference are the elements themselves
    Given the C# file that mixes two elements of a span passed by ref
    When it is translated to C++ with "--profile <profile>"
    Then the C++ contains "mix(ply_at(s, 0), ply_at(s, 1));"
    And "F" of it gives 34 for the bytes 1 and 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The array behind a span is replaced during the call
    Given the C# file that replaces the array behind a span while a reference to its element is held
    When it is translated to C++ with "--profile cpp/cpp20"
    Then "F" of it gives 63 for the bytes 1 and 2

  Scenario: An element of a span of bool is refused
    Given the C# file that passes an element of a span of bool by ref
    When it is translated to C++ it is refused with "PLY1450: construct 'reference to an element of an array of bool' cannot be emitted as C++"

  Scenario: An element of an array of bool is refused
    Given the C# file that passes an element of an array of bool by ref
    When it is translated to C++ it is refused with "PLY1450: construct 'reference to an element of an array of bool' cannot be emitted as C++"
