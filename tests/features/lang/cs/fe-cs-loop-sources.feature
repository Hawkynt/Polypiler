@Layer.core
Feature: Loops over a variable the body replaces in C# sources
  A foreach evaluates what it walks once, whatever its body does with the variable it came from (#4051).

  @EndToEnd
  Scenario: The loop walks the array it was given
    Given the C# method "public static int F(int n) { int[] a = { n, 2 }; var r = 0; foreach (var x in a) { r = r * 10 + x; a = new int[] { 7, 8, 9 }; } return r * 10 + a.Length; }"
    When it is translated and node calls F(1)
    Then the result is 123

  @EndToEnd
  Scenario: A loop that leaves its variable alone walks it
    Given the C# method "public static int F(int n) { int[] a = { n, 2 }; var r = 0; foreach (var x in a) r = r * 10 + x; return r; }"
    When it is translated and node calls F(1)
    Then the result is 12
