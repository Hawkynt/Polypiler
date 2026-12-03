@Layer.core
Feature: Target profiles declare optional forms

  A borrowed rewrite that is legal everywhere but worthwhile on few targets asks the cost model whether
  the target realizes its form (#1205). The cost profile lists such forms under the key forms; every name
  must be registered in spec/optimize/forms.yaml. A listed form never changes a cost and never makes a
  rewrite legal. The test profiles are tests/fixtures/optimize/cost/wide.yaml, which lists all nine
  forms, and narrow.yaml, which lists none.

  Scenario: A listed form is available and an unlisted one is not
    Given a cost profile that lists "forms: [data.overlap, alloc.stack]"
    When the cost model reads that profile
    Then the forms "data.overlap" and "alloc.stack" are available
    And the form "storage.soa" is not available
    And the form "simd" is available exactly as for the same profile without the forms key

  Scenario Outline: A profile without the key lists nothing, the wide profile lists everything
    Given the test profile "<profile>"
    When the cost model reads that profile
    Then <count> of the nine registered forms are available

    Examples:
      | profile | count |
      | narrow  | 0     |
      | wide    | 9     |

  Scenario Outline: A form list the registry does not back is refused
    Given a cost profile that lists "<forms>"
    When the cost model reads that profile
    Then reading fails with PLY0356 whose message contains "<problem>"

    Examples:
      | forms                             | problem                                       |
      | forms: [data.overlapp]            | forms: unknown form 'data.overlapp'           |
      | forms: [Data.Overlap]             | forms: unknown form 'Data.Overlap'            |
      | forms: [alloc.stack, alloc.stack] | forms: 'alloc.stack' listed twice             |
      | forms: alloc.stack                | forms: expected a list of strings             |
      | forms: [1]                        | forms: expected a list of strings             |
