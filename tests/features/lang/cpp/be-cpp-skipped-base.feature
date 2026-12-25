@EndToEnd @Layer.native
Feature: A C++ class made of an object literal runs no constructor of its base class
  An object literal that stands among the objects of a class becomes a class derived from it. A
  literal runs no constructor, but C++ calls the default constructor of a base class nobody names.

  Scenario: The base class has only a constructor with parameters
    Given the JavaScript class "constructor(size, seen) { this.size = size; this.seen = seen; made = made + 1; }" made with "7, 1" beside the literal "{ size: 2, seen: 3 }"
    When it is translated to C++ and compiled with g++
    Then the program prints 1094

  Scenario: The constructor of the base class has no parameters and counts its calls
    Given the JavaScript class "constructor() { this.size = 7; this.seen = 1; made = made + 1; }" made with "" beside the literal "{ size: 2, seen: 3 }"
    When it is translated to C++ and compiled with g++
    Then the program prints 1094

  Scenario: A caller cannot make an object without its constructor
    Given the JavaScript class "constructor(size, seen) { this.size = size; this.seen = seen; made = made + 1; }" made with "7, 1" beside the literal "{ size: 2, seen: 3 }"
    When it is translated to C++
    Then g++ refuses a caller that makes a Part without arguments
