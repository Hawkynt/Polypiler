@EndToEnd @Layer.core
Feature: Optional arrays in VBScript
  An optional of an array is the array itself in VBScript, or Null, and VBScript copies an array on
  assignment (#1798). A copy no run can tell from sharing is written; an array a run could tell is
  shared through a holder, as a plain one is (#3434); where a place keeps a form of its own the copy
  is refused with PLY2650, naming it.

  Scenario: An owned array moved into an optional is written
    Given the optional array program "an owned array moved into an optional"
    When it is translated to VBScript and run by cscript
    Then it prints what the interpreter computes and no diagnostic is reported

  Scenario Outline: An array shared through an optional is one array
    Given the optional array program "<program>"
    When it is translated to VBScript and run by cscript
    Then it prints what the interpreter computes and no diagnostic is reported

    Examples:
      | program                                              |
      | an array changed after it was made optional          |
      | an unwrap into a second local, changed               |
      | ?? into a second local, changed, naming its fallback |
      | an optional field given an array and returned        |
      | an array wrapped into a captured optional            |
      | an unwrap for a function value of the module         |
      | an optional parameter of a function value            |

  Scenario: An optional unwrapped for a function of another script is refused
    Given the optional array program "an unwrap for a function value"
    When it is translated to VBScript
    Then the translation is refused with PLY2650 naming "the array o passed to a function value"
