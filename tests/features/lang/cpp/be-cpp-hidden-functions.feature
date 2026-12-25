@EndToEnd @Layer.native
Feature: A C++ call reaches the function the source names
  A variable or a member with the name of a function hides it in C++. A call of a hidden function is
  qualified with its namespace; every other call keeps the bare name.

  Scenario: A method calls the function of its own name
    Given a C# method "Size" that returns 2 more than the static function "Size" giving 40
    When it is translated to C++ and compiled with g++
    Then the program compiles and gives 42

  Scenario: A call no name hides stays bare
    Given a C# method "Total" that returns 2 more than the static function "Size" giving 40
    When it is translated to C++
    Then no call in the source is qualified
