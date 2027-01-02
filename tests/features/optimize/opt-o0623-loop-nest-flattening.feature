@Layer.core
Feature: O0623 run a nest over consecutive elements as one loop
  A nest that visits the elements y * w + x visits them in order, which one loop does without the
  product (#4623).

  Scenario: Clearing an image
    Given a nest that sets p[y * w + x] = 0 for a height of 480 and a width of 640
    When it is optimized with only O0623 enabled
    Then one loop runs over 307200 elements and contains no multiplication

  Scenario: A product that does not fit
    Given the same nest with a 32-bit counter and unknown height and width
    When it is optimized with only O0623 enabled
    Then the nest is unchanged and the report says "h * w may overflow"

  Scenario: Switched off
    Given a nest that sets p[y * w + x] = 0 for a height of 480 and a width of 640
    When it is optimized with O0623 disabled
    Then the nest is unchanged and the report is empty
