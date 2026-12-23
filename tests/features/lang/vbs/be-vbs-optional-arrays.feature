@EndToEnd @Layer.core
Feature: Optional arrays in VBScript
  An optional of an array is the array itself in VBScript, or Null, and VBScript copies an array on
  assignment (#1798). Wrapping an array in an optional, unwrapping it and ?? are checked by the copy
  rules of a plain array (#1772): a copy no run can tell from sharing is written, every other copy is
  refused with PLY2650, naming the copy.

  Scenario: An owned array moved into an optional is written
    Given the optional array program "an owned array moved into an optional"
    When it is translated to VBScript and run by cscript
    Then it prints what the interpreter computes and no diagnostic is reported

  Scenario Outline: A copy through an optional a run could tell from sharing is refused
    Given the optional array program "<program>"
    When it is translated to VBScript
    Then the translation is refused with PLY2650 naming "<copy>"

    Examples:
      | program                                    | copy                             |
      | an array changed after it was made optional | the array array assigned to held |
      | an unwrap into a second local, changed      | the array o assigned to b        |
      | ?? into a second local, changed, naming its fallback | the array a assigned to b |
