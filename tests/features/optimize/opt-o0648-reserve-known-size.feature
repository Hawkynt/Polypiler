@Layer.core
Feature: O0648 give a growing sequence its final size when the number of elements is known
  A list a counted loop fills is made with room for what the loop appends, so that it does not
  grow on the way (#4648).

  Scenario: A list of squares
    Given a C# loop that adds i * i for i below n to a new list
    When it is optimized with only O0648 enabled
    Then the output creates the list with capacity n, and n = 0 gives an empty list

  Scenario: A length from outside
    Given a loop bounded by a length read from the input
    When it is optimized with only O0648 enabled
    Then the capacity is at most the cap of the cost model

  Scenario: Switched off
    Given a C# loop that adds i * i for i below n to a new list
    When it is optimized with O0648 disabled
    Then the list is made without a capacity and the report is empty
