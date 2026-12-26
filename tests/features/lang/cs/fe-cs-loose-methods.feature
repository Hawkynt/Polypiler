@Layer.core
Feature: Methods of a class with parameters by reference in C# sources

  A private or internal method of a class that takes a parameter by reference imports as a function of
  the module that takes the object first (#3702).

  Scenario: A private method that takes a field by reference is a function of the module
    Given the file "Cpu.cs" with content "public sealed class Cpu { private ushort _ix = 7; private void Step(ref ushort index) { index += 2; } public int Run(int n) { for (var i = 0; i < n; ++i) this.Step(ref this._ix); return _ix; } }"
    When I run "polypiler translate Cpu.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/CpuModule.cs" contains "Cpu_Step(this, ref"

  Scenario: A public method that takes a parameter by reference is refused
    Given the file "Cpu.cs" with content "public sealed class Cpu { public void Step(ref int index) { index += 2; } }"
    When I run "polypiler translate Cpu.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"

  Scenario: Two branches with an out variable of one name
    Given the file "Two.cs" with content "public static class Two { private static int M(int v, out bool c) { c = v > 2; return v * 2; } public static int F(int n) { if (n > 1) { var s = M(n, out var c); return c ? s + 1 : s; } else { var s = M(n + 1, out var c); return c ? s + 5 : s; } } }"
    When I run "polypiler translate Two.cs --from csharp --to csharp --output out"
    Then the exit code is 0

  Scenario: A ref argument that is no place is refused by name
    Given the file "Two.cs" with content "public static class Two { private static readonly (int A, int B)[] T = { (1, 2), (3, 4) }; private static void R(ref int x) => ++x; public static int F(int n) { R(ref T[0].A); return n; } }"
    When I run "polypiler translate Two.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a ref argument that names no variable, element or field"
