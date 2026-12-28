@Layer.core
Feature: Read-only array fields a constructor may leave null in C# sources

  The IR has an array in every read-only field, so a field that may have none is not read-only there (#3680).

  Scenario: A field given an array in a branch
    Given the file "Model.cs" with content "public class Model { private readonly byte[] _t; public Model(bool b) { if (b) this._t = new byte[3]; } public int G() => this._t == null ? 0 : this._t.Length; } public static class Models { public static int F(int n) => new Model(n > 0).G(); }"
    When I run "polypiler translate Model.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Models.cs" contains "private byte[] _t;"

  Scenario: A field every constructor gives an array stays read-only
    Given the file "Model.cs" with content "public class Model { private readonly byte[] _t; public Model(int n) { this._t = new byte[n]; } public int G() => this._t.Length; } public static class Models { public static int F(int n) => new Model(n).G(); }"
    When I run "polypiler translate Model.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Models.cs" contains "private readonly byte[] _t;"
