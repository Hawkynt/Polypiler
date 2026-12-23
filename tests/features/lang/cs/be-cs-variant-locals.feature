@Slow @Layer.core
Feature: Variant locals in C#
  A variant local declared with a variant made of its tag is an object, not var, which C# would type
  as the VariantBox the tag is written as (#1795); it then takes any value later.

  Scenario Outline: A variant local made of its tag takes any value later
    Given a variant local declared as the variant of the tag <tag>
    And assigned a parameter later
    When it is translated to csharp
    Then the local is declared object and F("x") returns "x"

    Examples:
      | tag       |
      | Undefined |
      | Null      |
      | I64       |
