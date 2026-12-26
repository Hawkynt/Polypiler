@EndToEnd @Layer.native
Feature: C++ names the type of a value once
  A constant is its number where the place names the type, a container is written without the type its variable has,
  and a shared one is made from what it holds. A place that takes its type from the value keeps the cast.

  Scenario Outline: A value in a place that names its type is written without it
    Given the C# class with narrow constants
    When it is translated to C++
    Then the C++ source contains "<text>"

    Examples:
      | text                                                              |
      | constexpr std::array<std::uint8_t, 3> ply_c_box = {1u, 2u, 255u}; |
      | constexpr std::array<std::int8_t, 3> ply_c_low = {-128, 0, 127};  |
      | std::vector<std::uint8_t> a = {1u, 2u, static_cast                |

  Scenario: A constant whose place takes its type from the value keeps the cast
    Given the C# class with narrow constants
    When it is translated to C++
    Then the C++ source contains "std::fill(a.begin(), a.end(), static_cast<std::uint8_t>(3u));"

  Scenario: The program gives what .NET gives
    Given the C# class with narrow constants
    When it is translated to C++ and compiled with g++
    Then it prints what .NET prints
