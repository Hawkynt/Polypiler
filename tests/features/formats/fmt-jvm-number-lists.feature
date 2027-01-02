@EndToEnd @Layer.jvm
Feature: Lists of numbers on the JVM
  A list of numbers is a growing primitive array (#3054): no number is boxed for it.

  Scenario: A growing array of numbers boxes nothing
    Given the JavaScript
      """
      export function f(n) { const a = []; for (let i = 0; i < n; ++i) a.push(i * 7 & 255); let s = 0; for (let i = 0; i < a.length; ++i) s = s * 31 + a[i] | 0; return s; }
      """
    When it is translated to JVM bytecode
    Then no class of it calls valueOf of a box
    And java prints "0 7 1887714398" for f of 1, 2 and 100, as node does

  Scenario: A list of strings stays an ArrayList
    Given the JavaScript
      """
      export function f(n) { const a = []; for (let i = 0; i < n; ++i) a.push("x" + i); return a.length; }
      """
    When it is translated to JVM bytecode
    Then the translation has no list class of its own
    And java prints "0 3" for f of 0 and 3, as node does

  Scenario: An index behind the last element is refused
    Given the C# list method "static int At(int i) { var list = new List<int> { 1, 2, 3 }; return list[i]; }"
    When it is translated to JVM bytecode
    Then java prints "3" for At of 2
    And At of 3 throws java.lang.IndexOutOfBoundsException with "Index 3 out of bounds for length 3"

  Scenario: A list made of new numbers keeps their array
    Given a module whose function makes a list of the array literal 3, n, 5, writes 9 to its first element and returns the sum
    When it is translated to JVM bytecode
    Then java prints "18" for Run of 4
    And the class of the module never calls "copyOf"

  Scenario: A list made of a parameter copies it
    Given a module whose function makes a list of its array parameter, writes 9 to the first element of the list and returns the first of the array
    When it is translated to JVM bytecode
    Then java prints 1 for Run of an array of 1 and 2
    And the class of the module calls "copyOf"

  Scenario: A list a counted loop fills is made with its size
    Given the C# list method "static int Squares(int n) { var list = new List<int>(); for (var i = 0; i < n; i++) list.Add(i * i); return list.Count == 0 ? -1 : list[list.Count - 1]; }"
    When it is translated to JVM bytecode
    Then java prints "9801 -1" for Squares of 100 and 0
    And the class of the module makes the list with its size

  Scenario: A loop that may add nothing gives a list no size
    Given the C# list method "static int Some(int n) { var list = new List<int>(); for (var i = 0; i < n; i++) if (i % 3 == 0) list.Add(i); return list.Count; }"
    When it is translated to JVM bytecode
    Then java prints "34" for Some of 100
    And the class of the module makes the list without a size
