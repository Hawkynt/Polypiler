@Layer.core
Feature: Steps of fields inside expressions in C# sources
  The C# frontend takes a step of a field of this in front of the statement that uses its value (#3093).

  Scenario: A cursor in a field is stepped in front of the statement
    Given the file "Snippet.cs" with content "public static class Snippet { sealed class Reader { readonly byte[] _d; int _p; public Reader(byte[] d) { this._d = d; } public int Next() { return this._d[this._p++]; } } public static int F(byte[] d) { var r = new Reader(d); var a = r.Next(); return a * 256 + r.Next(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A step that is taken only sometimes is refused
    Given the file "Snippet.cs" with content "public static class Snippet { sealed class Reader { readonly byte[] _d; int _p; public Reader(byte[] d) { this._d = d; } public int Next() { var x = this._p < 9 ? this._d[this._p++] : 0; return x; } } public static int F(byte[] d) { var r = new Reader(d); return r.Next(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a step of a field whose value is used"
