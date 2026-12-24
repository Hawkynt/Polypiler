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
