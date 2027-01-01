@EndToEnd @Layer.native
Feature: C++ holds a value whose kind is known when the program runs
  A value of the dynamic type is a PlyVariant: a std::variant of the kinds the module uses, with the tag of
  the kind it holds. What it holds is read as the kind it is, and std::bad_cast is thrown for any other.

  Scenario Outline: A caller passes an integer, a number or nothing
    Given the Visual Basic function "Public Function Added(ByVal v As Variant) As Variant: Added = v + 1: End Function" of any value
    When the function of any value is translated to C++ with "<profile>" and compiled with g++
    Then its header contains "PlyVariant added(const PlyVariant& v);"
    And its header contains "struct PlyVariant {"
    And it gives the kind "PlyVariant::I16" and the value 5 for "PlyVariant::of<PlyVariant::I16>(std::int16_t{4})"
    And it gives the kind "PlyVariant::F64" and the value 3.5 for "PlyVariant::of<PlyVariant::F64>(2.5)"
    And it gives the kind "PlyVariant::F64" and the value 13 for "PlyVariant::of<PlyVariant::String>("12")"
    And it gives the kind "PlyVariant::I16" and the value 1 for "PlyVariant{}"

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A value that is missing stays missing, and is no number
    Given the Visual Basic function "Public Function Added(ByVal v As Variant) As Variant: Added = v + 1: End Function" of any value
    When the function of any value is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the kind it gives for "PlyVariant::of<PlyVariant::Null>()" is "PlyVariant::Null"
    And reading "PlyVariant::I16" of what it gives for "PlyVariant::of<PlyVariant::Null>()" throws std::bad_cast
