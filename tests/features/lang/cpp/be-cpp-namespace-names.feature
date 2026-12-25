@EndToEnd @Layer.native
Feature: The namespace of a C++ translation is no name of the C library
  The namespace of a translation is the name of its module. The C library declares its functions and types in
  the global namespace, and a namespace beside a function of the same name does not compile: it gets a suffix.

  Scenario Outline: A module named as a function of the C library compiles
    Given a C# class "<class>" with a function "Run" that returns 42
    When it is translated to C++ and compiled with g++
    Then the program compiles and "<namespace>::run()" gives 42

    Examples:
      | class  | namespace |
      | Random | random_   |
      | Y0     | y0_       |
      | Errno  | errno_    |

  Scenario: A module with a name of its own keeps it
    Given a C# class "Randomize" with a function "Run" that returns 42
    When it is translated to C++
    Then the namespace is "randomize"

  Scenario: A given namespace is not changed
    Given a C# class "Random" with a function "Run" that returns 42
    When it is translated to C++ with the namespace "index"
    Then the namespace is "index"
