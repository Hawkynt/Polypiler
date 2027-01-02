@Layer.core
Feature: Methods of a class with parameters by reference in C# sources

  A method of a class that takes a parameter by reference and that the source calls imports as a function of
  the module that takes the object first (#3702, #4471).

  Scenario: A private method that takes a field by reference is a function of the module
    Given the file "Cpu.cs" with content "public sealed class Cpu { private ushort _ix = 7; private void Step(ref ushort index) { index += 2; } public int Run(int n) { for (var i = 0; i < n; ++i) this.Step(ref this._ix); return _ix; } }"
    When I run "polypiler translate Cpu.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/CpuModule.cs" contains "Cpu_Step(this, ref"

  Scenario: A public method that takes a parameter by reference is called on another object
    Given the file "Coder.cs" with content "public sealed class Coder { private uint _range = 9; public int Bit(ref int p) { var b = (int)(this._range & 1); p += b + 3; this._range >>= 1; return b; } } public static class Run { public static int F(int n) { var c = new Coder(); var p = n; var r = 0; for (var i = 0; i < 4; ++i) r = r * 2 + c.Bit(ref p); return r * 100 + p; } }"
    When I run "polypiler translate Coder.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Run.cs" contains "Coder_Bit(c, ref p)"

  Scenario: A public method that takes a parameter by reference and that nothing calls is refused
    Given the file "Cpu.cs" with content "public sealed class Cpu { public void Step(ref int index) { index += 2; } }"
    When I run "polypiler translate Cpu.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "the public method Step, which takes a parameter by reference and which nothing in the source calls"

  Scenario: Two branches with an out variable of one name
    Given the file "Two.cs" with content "public static class Two { private static int M(int v, out bool c) { c = v > 2; return v * 2; } public static int F(int n) { if (n > 1) { var s = M(n, out var c); return c ? s + 1 : s; } else { var s = M(n + 1, out var c); return c ? s + 5 : s; } } }"
    When I run "polypiler translate Two.cs --from csharp --to csharp --output out"
    Then the exit code is 0

  Scenario: A ref argument that is no place is refused by name
    Given the file "Two.cs" with content "public static class Two { private static readonly (int A, int B)[] T = { (1, 2), (3, 4) }; private static void R(ref int x) => ++x; public static int F(int n) { R(ref T[0].A); return n; } }"
    When I run "polypiler translate Two.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a ref argument that names no variable, element or field"
