@Layer.core
Feature: Shared semantic feature registry
  The registry (#150) holds the semantic features of PRD §30.1 as data: one name per feature, its row,
  the fallbacks its lowering issue defines and that issue. A misspelt name is refused, never aliased,
  and the features a module uses are read from its IR, not declared.

  Scenario: The shipped registry covers every row of PRD §30.1
    Given the file "spec/objects/features.yaml"
    When the registry is loaded
    Then it holds 47 features in 20 rows
    And "interface-dispatch" has row "classes" and fallbacks "dispatch-tree, dispatch-table"
    And 17 features have planned false

  Scenario Outline: A misspelt feature name is refused with a suggestion
    When a diagnostic is requested for the contract "<given>"
    Then error PLY0701 is reported with the text "<text>"

    Examples:
      | given         | text                                                                       |
      | closures      | unknown object-model feature 'closures'; did you mean 'closure'?           |
      | generic-types | unknown object-model feature 'generic-types'; did you mean 'generic-type'? |
      | mixins        | unknown object-model feature 'mixins'                                      |

  Scenario: A registry with two spellings of one feature does not load
    Given a registry file that lists "closure" twice
    When the registry is loaded
    Then error PLY0700 names "duplicate name 'closure'"
    And no registry object is returned

  Scenario: Feature usage is collected from the IR, not declared
    Given a module whose only object-model opcode is one registered with feature "generator"
    When FeatureUsage.Collect runs
    Then the result is exactly "generator"
