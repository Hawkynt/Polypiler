@Layer.core
Feature: Tuples with a text in C# sources
  A tuple with a text, an object or a collection is an object with read-only fields; what would tell it
  from a value is refused (#4108).

  @EndToEnd
  Scenario: A list of names and sizes is walked
    Given the C# method "public static int F(int n) { var l = new System.Collections.Generic.List<(string Name, int Size)>(); for (var i = 0; i < n; ++i) l.Add(('e' + i.ToString(), i * 10)); var sum = 0; foreach (var (name, size) in l) sum += name.Length * size; return sum; }"
    When it is translated and node calls F(4)
    Then the result is 120

  Scenario: A comparison is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static bool F(int n) { var a = (\"a\", n); return a == (\"a\", 2); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "EqualsExpression on Tuple_str_i32"
