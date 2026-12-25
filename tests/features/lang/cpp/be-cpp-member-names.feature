@EndToEnd @Layer.native
Feature: Members of a C++ class have names of their own
  C++ has one scope for the fields and the methods of a class. A field that meets the name of an
  override in snake_case gets a suffix; the name of the override stays.

  Scenario: A field beside an override of the same name
    Given a C# class Sum with the field "result" that overrides "Result()" of its base class
    When it is translated to C++ and compiled with g++
    Then the program compiles and Result() gives 42

  Scenario: A class without a meeting of names keeps them
    Given a C# class Sum with the field "total" that overrides "Result()" of its base class
    When it is translated to C++
    Then its field is named "total" and no member has a suffix
