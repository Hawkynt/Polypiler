@Layer.core
Feature: Keys declared further down in C# sources
  A key may be of a type the file declares later; a record as a key, which .NET compares by its fields, is
  refused by name, as a key of the IR is the object itself (#4484).

  Scenario: A dictionary keyed by an object of a class declared later
    Given the file "Reader.cs" with content "using System.Collections.Generic; public sealed class Reader { private Dictionary<Head, int> _d = new Dictionary<Head, int>(); public int F(Head h) { this._d[h] = 1; return this._d.Count; } } public sealed class Head { public int A; }"
    When I run "polypiler translate Reader.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A dictionary keyed by a record declared later
    Given the file "Reader.cs" with content "using System.Collections.Generic; public sealed class Reader { private Dictionary<Head, byte[]> _d = new Dictionary<Head, byte[]>(); public int F(int n) { var h = new Head(n, 2); this._d[h] = new byte[n]; return this._d[h].Length; } } public sealed record Head(int A, int B);"
    When I run "polypiler translate Reader.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a key that is the record Head, which .NET compares by its fields"

  Scenario: A key with a time stays refused
    Given the file "Reader.cs" with content "using System; using System.Collections.Generic; public sealed class Reader { private Dictionary<Head, int> _d = new Dictionary<Head, int>(); public int F() => this._d.Count; } public sealed record Head(DateTime A, int B);"
    When I run "polypiler translate Reader.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a key that is Head, which .NET compares without the kind of its DateTime"
