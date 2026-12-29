@EndToEnd @Layer.native
Feature: A global of C++ is made by a function of the file
  JavaScript declares a function before anything runs, C++ from its line on. A table a private function
  makes needs the declaration of the function in front of it.

  Scenario Outline: A table made by a private function
    Given the JavaScript table "const table = make(4);" of a private function make that counts squares
    When it is translated to C++ for "<profile>"
    Then g++ builds it and the program prints "0 1 4 9"

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The function stays private
    Given the JavaScript table "const table = make(4);" of a private function make that counts squares
    When it is translated to C++ for "cpp/cpp20"
    Then the header does not name "make"
