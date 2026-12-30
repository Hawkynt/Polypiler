@Layer.core
Feature: Fields that hold collections in C# sources
  A field of a class holds a list, a dictionary or a set of anything a variable may hold one of (#4050).

  @EndToEnd
  Scenario: A class keeps a list of objects
    Given the C# method "private sealed class Item(int size) { public int Size = size; } private sealed class Box { private readonly System.Collections.Generic.List<Item> _items = new(); public void Add(int n) => this._items.Add(new Item(n)); public int Total() { var r = 0; foreach (var i in this._items) r += i.Size; return r; } } public static int F(int n) { var b = new Box(); b.Add(n); b.Add(4); return b.Total(); }"
    When it is translated and node calls F(3)
    Then the result is 7

  Scenario: A record that compares its list is refused
    Given the file "Snippet.cs" with content "using System; using System.Collections.Generic; public sealed record Box(List<string> Names); public static class Snippet { public static int F(int n) => new Box(new List<string>()).Names.Count; }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
