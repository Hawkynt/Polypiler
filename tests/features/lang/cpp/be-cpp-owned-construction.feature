@EndToEnd @Layer.native
Feature: A C++ constructor runs on an object that is owned and of its own class
  A constructor may hand its object on, or call a method a derived class overrides. C++ runs a constructor
  before a std::shared_ptr owns the object and before the object is one of the derived class.

  Scenario: A constructor calls a method that stores the object in another one
    Given the JavaScript class "constructor() { this.next = 4; this.root = this.grow(); }" whose derived class overrides nothing
    When it is translated to C++ and compiled with g++
    Then the program prints 55

  Scenario: A constructor calls a method the derived class overrides
    Given the JavaScript class "constructor() { this.next = 4; this.root = null; this.setup(); }" whose derived class overrides setup
    When it is translated to C++ and compiled with g++
    Then the program prints 9

  Scenario: A caller cannot make an object around its constructor
    Given the JavaScript class "constructor() { this.next = 4; this.root = this.grow(); }" whose derived class overrides nothing
    When it is translated to C++
    Then g++ refuses a caller that makes a Tree without its factory

  Scenario: A constructor that only stores is written as a C++ constructor
    Given the JavaScript class "constructor() { this.next = 4; this.root = null; }" whose derived class overrides nothing
    When it is translated to C++
    Then the header declares "Tree();" and no "construct"
