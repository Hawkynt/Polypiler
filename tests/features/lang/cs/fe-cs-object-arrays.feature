@Layer.core
Feature: Arrays of objects in C# sources

  An array of a class or an interface of the source holds references. It is made with its elements, or every
  element is given before one can be read (#4474).

  Scenario: A table of models in a field is an array of objects
    Given the file "Bank.cs" with content "public sealed class Model { public int Count = 1; public int Next(int x) { this.Count += x; return this.Count; } } public sealed class Bank { private readonly Model[] _models = new Model[4]; public Bank() { for (var i = 0; i < 4; ++i) this._models[i] = new Model(); } public int Run(int n) { foreach (var m in this._models) n = n * 3 + m.Next(n & 7); return n; } }"
    When I run "polypiler translate Bank.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: An array of objects with empty places is refused by name
    Given the file "Holes.cs" with content "public sealed class Model { public int Count = 1; } public static class Holes { public static int F(int n) { var a = new Model[5]; a[n] = new Model(); var r = 0; foreach (var m in a) if (m == null) ++r; return r; } }"
    When I run "polypiler translate Holes.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "new Model[5], an array of objects without its elements, which .NET fills with null"
