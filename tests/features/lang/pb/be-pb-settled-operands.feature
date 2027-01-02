@EndToEnd @Layer.basic
Feature: PowerBASIC runs a call before the access whose store it may move
  Lists, shared arrays and objects live in shared PowerBASIC arrays that grow with REDIM PRESERVE.
  PowerBASIC takes the address of such an array before it evaluates a subscript, so a call in the list,
  the object, the index or an element runs first (#4529). The expected values are those of .NET 10.

  Scenario Outline: An access through a call reads what the call left
    Given the C# class Demo, whose functions make lists and objects that outgrow their stores
    When it is translated to PowerBASIC <dialect> and runs under PB-Compiler and DOSBox-X
    Then its functions return
      | function    | value | what it accesses                                                |
      | Element     | 11    | an element of a list a call returns                             |
      | Text        | 3     | the length of a string in a list a call returns                 |
      | Field       | 19    | a field of an object a call returns                             |
      | TextField   | 2     | a string field of an object a call returns                      |
      | Chained     | 38    | a field of a field of an object a call returns                  |
      | FieldsList  | 4     | an element of a list in a field of an object a call returns     |
      | ListsObject | 20    | a field of an object in a list a call returns                   |
      | Index       | 407   | an index and a stored value that calls return                   |
      | NewArray    | 321   | the elements of a new shared array, each from a call            |
      | Through     | 7     | an index the call of a function value returns                   |
      | Condition   | 369   | elements and fields in a loop's condition and a short circuit   |
      | Replaced    | 360   | a list and an array field that the call in the index replaces   |
      | Stepped     | 161   | an element of an array a call returns, stepped twice            |
      | TypeTests   | 12    | the calls made by two type tests of several classes             |
      | NoCall      | 24    | an index, a field and a value without a call that grows a store |

    Examples:
      | dialect |
      | pb35    |
      | pb36    |

  Scenario: An index outside a list a call returns still raises the error of the original
    Given the C# class Demo, whose functions make lists and objects that outgrow their stores
    When it is translated to PowerBASIC pb35 and runs under PB-Compiler and DOSBox-X
    Then "Outside" stops with error 5
    And "Missing" stops with error 91
