@Layer.core
Feature: Fields that hold collections in C# sources
  A field of a class holds a list, a dictionary or a set of anything a variable may hold one of (#4050).

  @EndToEnd
  Scenario: A class keeps a list of objects
    Given the C# method "private sealed class Item(int size) { public int Size = size; } private sealed class Box { private readonly System.Collections.Generic.List<Item> _items = new(); public void Add(int n) => this._items.Add(new Item(n)); public int Total() { var r = 0; foreach (var i in this._items) r += i.Size; return r; } } public static int F(int n) { var b = new Box(); b.Add(n); b.Add(4); return b.Total(); }"
    When it is translated and node calls F(3)
    Then the result is 7

  @EndToEnd
  Scenario: A record compares its list of texts by the reference
    Given the C# method "private sealed record Box(System.Collections.Generic.List<string> Names); public static int F(int n) { var l = new System.Collections.Generic.List<string>(); var a = new Box(l); return (a == new Box(l) ? 10 : 0) + (a == new Box(new System.Collections.Generic.List<string>()) ? 20 : 0) + n; }"
    When it is translated and node calls F(3)
    Then the result is 13
