@EndToEnd @Layer.basic
Feature: PowerBASIC region release of allocations that die with their call
  The PowerBASIC backend keeps objects and lists in append-only pools of 64 KiB arrays. A function
  whose allocations, its own and those of everything it calls, all die when it returns is a region
  (O0503, #3815): it marks the top of every pool it reaches when it starts and sets them back at every exit. A
  function that returns, stores, captures or passes on a reference keeps its allocations, and the opt
  report says why. The expected values are those of the C# source.

  Scenario Outline: A loop of temporary tables stays within PowerBASIC's arrays
    Given a class whose instances hold a list of 256 DWORDs and a list of numbers
    And "Loop(n)" that makes one instance per iteration and adds a number it reads from it
    When the module is translated to PowerBASIC <dialect> and Loop is called with <n> under PB-Compiler and DOSBox-X
    Then the outcome is <sum>
    And the opt report lists "region: Instance released"

    Examples:
      | dialect | n   | sum   |
      | pb35    | 1   | 1     |
      | pb35    | 60  | 1830  |
      | pb35    | 400 | 80200 |
      | pb36    | 400 | 80200 |

  Scenario: Without region release the same loop runs out of array space
    Given the same module
    When it is translated with "--disable-opt O0503" and Loop is called with 400
    Then the program stops with "OUT OF ARRAY SPACE"

  Scenario: A list a function returns stays readable
    Given "Make()" that returns a new list of 1 and 2, and "Both()" that reads both elements of it
    When Both is called
    Then the outcome is 12
    And the opt report lists "region: Make kept: returns a reference"

  Scenario: Objects added to an older list stay readable
    Given a static list "Log" and "Remember()" that adds a new object holding 9 to it
    When "Remembered()" calls Remember three times and sums the values of Log
    Then the outcome is 273
    And the opt report lists "region: Remember kept: grows a list older than the call"

  Scenario: A new array starts at zero in space a call released
    Given "Counted(seed)" that adds to one element of a new array of 4 DWORDs, and "CountedTwice()" that calls it twice
    When CountedTwice is called
    Then the outcome is 505
    And the opt report lists "region: Counted released"

  Scenario: A list a parameter is pointed to stays readable
    Given "Put(given, value)" that adds to the static list "Log" instead of the list it is given, and "PutOne(value)" that gives it a new one
    When "Redirected()" calls PutOne with 7, 8 and 0 and reads Log
    Then the outcome is 782
    And the opt report lists "region: PutOne kept: calls 'Put', which grows a list older than the call"

  Scenario: A list stays readable across calls of lambdas that release their own
    Given "Applied(n)" that keeps a list of its own while it calls two lambdas that each make one
    When Applied is called with 4
    Then the outcome is 752
    And the opt report lists "region: AppliedFn1 released"
