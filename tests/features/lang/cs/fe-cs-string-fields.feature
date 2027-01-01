@Layer.core
Feature: String members of classes in C# sources

  A string member of a class imports where it holds a string whenever it can be read: a computed
  property, a field with an initializer, a field every constructor assigns first (#3616). One that may be
  null is followed to where it is joined or tested, and refused by name where no null may go (#4346).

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

  Scenario: A string property that is null until it is assigned imports
    Given the file "Snippet.cs" with content "public sealed class Entry { public string? Comment { get; set; } public string Text() => \"<\" + Comment + \">\"; } public static class Snippet { public static int F(int i) { var e = new Entry(); if (i > 3) e.Comment = \"c\"; return e.Comment == null ? e.Text().Length : 7; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Comment"

  Scenario: A string that may be null in a list is refused
    Given the file "Snippet.cs" with content "public sealed class Entry { public string? Comment { get; set; } } public static class Snippet { public static int F(int i) { var l = new System.Collections.Generic.List<string?>(); l.Add(new Entry().Comment); return l.Count + i; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a string that may be null as the argument"

  Scenario: A record with a string compares by value
    Given the file "Snippet.cs" with content "public sealed record Entry(string Name, long Size); public static class Snippet { public static bool F(int i) => new Entry(\"a\", i) == new Entry(\"a\", 3); }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "class Entry"

  Scenario: A list of records with a string that is searched is refused
    Given the file "Snippet.cs" with content "public sealed record Entry(string Name); public static class Snippet { public static bool F(int i) { var l = new System.Collections.Generic.List<Entry>(); l.Add(new Entry(\"a\")); return l.Contains(new Entry(\"b\")); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Contains of Entry, which compares by a function of its own"
