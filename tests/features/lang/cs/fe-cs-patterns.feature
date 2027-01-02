@Layer.core
Feature: Patterns on scalar values in C# sources
  The C# frontend imports constant, relational and combined patterns of is and switch as the comparisons
  they are, and refuses the patterns it does not know (#2991). A tuple written where it is tested is tested by part (#3917).

  Scenario: A range pattern is two comparisons in Python
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(int n) => n is >= 1 and <= 4; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A switch expression that leaves values out is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) => n switch { 1 => 10, 2 => 20 }; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a switch expression that does not cover every value"

  Scenario: A property pattern with another type than the value's is refused by name
    Given the file "Snippet.cs" with content "public class A { public int N; } public class B : A { public int M; } public static class Snippet { static int K(A a) => a is B { M: 3 } ? 1 : 0; public static int F(int n) { var b = new B(); b.M = n; return K(b); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "'RecursivePattern'"

  @EndToEnd
  Scenario: A property pattern with the value's own type asks for a value and its members
    Given the C# method "private static int K(int[] a) => a is int[] { Length: 3 } ? 1 : 0; public static int F(int n) => K(new int[n]) * 100 + K(new int[2]) * 10 + K(null) + 5;"
    When it is translated and node calls F(3)
    Then the result is 105

  @EndToEnd
  Scenario Outline: A choice by two values is a comparison of each
    Given the C# method "public static int F(int n) => (n & 1, n > 1) switch { (0, false) => 1, (0, true) => 2, (1, false) => 3, _ => 4 };"
    When it is translated and node calls F(<n>)
    Then the result is <result>

    Examples:
      | n | result |
      | 0 | 1      |
      | 2 | 2      |
      | 1 | 3      |
      | 3 | 4      |

  Scenario: A tuple in a variable is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int n) { var p = (n, 2); return p switch { (1, 2) => 1, _ => 2 }; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a pattern on Tuple_i32_i32"

  @EndToEnd
  Scenario Outline: A list of classes holds for each of them
    Given the C# method "private static System.Exception Made(int k) => k switch { 0 => new System.FormatException(\"x\"), 1 => new System.InvalidOperationException(\"y\"), _ => null }; public static int F(int k) => (Made(k) is System.FormatException or System.OverflowException ? 1 : 2) * 10 + (Made(k) is not (System.FormatException or System.OverflowException) ? 1 : 2);"
    When it is translated and node calls F(<k>)
    Then the result is <result>

    Examples:
      | k | result |
      | 0 | 12     |
      | 1 | 21     |
      | 2 | 21     |

  Scenario: A filter that lists classes is imported for Go
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(int k) { try { if (k == 0) throw new System.FormatException(\"x\"); return 0; } catch (System.Exception e) when (e is System.FormatException or System.OverflowException) { return 1; } } }"
    When I run "polypiler translate Snippet.cs --from csharp --to go --output out"
    Then the exit code is 0

  Scenario: A name in front of or is the error of the compiler
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(object o) => o is string s or int; }"
    When I run "polypiler translate Snippet.cs --from csharp --to go --output out"
    Then the exit code is 4
