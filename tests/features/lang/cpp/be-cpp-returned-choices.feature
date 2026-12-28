@EndToEnd @Layer.native
Feature: C++ returns a choice of arrays by two returns
  A variable that is returned is moved, one that is a value of a choice is copied and so a second name of its array.

  Scenario: A buffer or a part of it is returned by value
    Given the C# file that returns its buffer or a part of it
    When it is translated to C++ with "--profile cpp/cpp20"
    Then the C++ contains "std::vector<std::uint8_t> g("
    And "F" of it gives 21 for the bytes 1 and 2

  Scenario: A choice of an array with two names stays shared
    Given the C# file that returns an array a variable names too
    When it is translated to C++ with "--profile cpp/cpp20"
    Then the C++ contains "std::shared_ptr<std::vector<std::uint8_t>> g("
    And "F" of it gives 7 for the bytes 1 and 2
