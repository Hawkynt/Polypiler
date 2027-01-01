@Layer.core
Feature: Steps in loop conditions and in returned choices in C# sources
  The C# frontend takes a step in the condition of a while or do, or in an arm of a returned ?:, where C# takes it (#3099).

  Scenario: The carry loop of a range coder and a byte reader are imported
    Given the file "Snippet.cs" with content "public static class Snippet { sealed class Coder { int _n = 3; readonly byte[] _d; int _p; public Coder(byte[] d) { this._d = d; } public int Next() => this._p < this._d.Length ? this._d[this._p++] : -1; public int Flush() { var s = 0; do { s += this.Next(); } while (--this._n != 0); return s; } } public static int F(byte[] d) { var c = new Coder(d); return c.Flush(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A postfix step in the condition of a do is refused
    Given the file "Snippet.cs" with content "public static class Snippet { sealed class Coder { int _n = 3; public int Flush() { var s = 0; do { s++; } while (this._n-- != 0); return s; } } public static int F() { var c = new Coder(); return c.Flush(); } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a step of a field whose value is used"
