@Layer.core
Feature: Structural shapes as records

  A map of a dynamic source built with constant keys and used only through them becomes a generated
  record with a field per key (#1588); a computed key keeps the map.

  Scenario: Two literals with the same keys share one record
    Given two allocation sites {x: 1, y: 2} and {x: 3, y: 4} reaching the variable p
    When the module of the shapes is de-dynamicized
    Then p has the type of one generated class with the fields x and y of type i32

  Scenario: A computed key keeps the map
    Given an allocation site {x: 1} of o read with a computed key
    When the module of the shapes is de-dynamicized
    Then o stays a variant map for a computed key
