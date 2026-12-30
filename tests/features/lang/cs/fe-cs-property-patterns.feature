@Layer.core
Feature: Property patterns in C# sources
  A property pattern is the test that there is a value and then the tests of its members (#4317).

  @EndToEnd
  Scenario: The length of an array decides
    Given the C# method "private static int Kind(byte[] d) => d is { Length: > 2 } ? 1 : d is not { Length: 0 } ? 2 : 3; public static int F(int n) => Kind(new byte[n]) * 100 + Kind(new byte[0]) * 10 + Kind(null);"
    When it is translated and node calls F(3)
    Then the result is 132

  Scenario: A member of a member in the pattern is refused
    Given the file "Other.cs" with content "public class Item { public byte[] Data; } public static class Other { public static int F(int n) { var d = new Item(); d.Data = new byte[n]; return d is { Data.Length: 3 } ? 1 : 0; } }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "a property pattern that names a member of a member"
