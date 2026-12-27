@Layer.core
Feature: String members of classes in C# sources

  A string member of a class imports where it holds a string whenever it can be read: a computed
  property, a field with an initializer, a field every constructor assigns first. One that may be
  null is refused by name (#3616).

  Scenario: A computed string property and one with an initializer import
    Given the file "Snippet.cs" with content "public sealed class Entry { public string Name { get; set; } = \"none\"; public string Path => \"/\" + Name; } public static class Snippet { public static int F(int i) { var e = new Entry { Name = i > 3 ? \"long\" : \"s\" }; return e.Path.Length + new Entry().Path.Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "none"

  Scenario: A string field that the constructor assigns imports
    Given the file "Snippet.cs" with content "public sealed class Entry { readonly string _name; public Entry(string name) { if (name.Length > 9) throw new System.ArgumentException(name); _name = name; } public int Size() => _name.Length; } public static class Snippet { public static int F(int i) => new Entry(i > 3 ? \"long\" : \"s\").Size(); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "_name"

  Scenario: A string property that is null until it is assigned is refused
    Given the file "Snippet.cs" with content "public sealed class Entry { public string? Comment { get; set; } } public static class Snippet { public static int F(int i) { var e = new Entry { Comment = \"c\" }; return e.Comment.Length + i; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a string field that may be null, Comment"
