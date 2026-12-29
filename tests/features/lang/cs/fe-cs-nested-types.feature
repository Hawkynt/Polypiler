@Layer.core
Feature: Types nested in a class in C# sources

  A type declared in a class imports as a type of the module that says where it stands, and the
  members of the class it uses are visible to it (#3667).

  Scenario: A list whose node is private to it imports
    Given the file "Stack.cs" with content "public class Stack { private sealed class Node { public int Value; public Node Next; } private Node _top; public void Push(int v) { var o = new Node(); o.Value = v; o.Next = _top; _top = o; } public int Pop() { var v = _top.Value; _top = _top.Next; return v; } }"
    When I run "polypiler translate Stack.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/StackModule.cs" contains "private sealed class Node"

  Scenario: A type in a generic class is refused
    Given the file "Box.cs" with content "public sealed class Box<T> { public sealed class Item { } } public static class Boxes { public static bool F() => new Box<int>() == null; }"
    When I run "polypiler translate Box.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a type nested in a generic class"
