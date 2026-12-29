@Layer.core
Feature: Unsafe members of classes in C# sources

  An unsafe method, constructor or property of a class imports as one of a static class does (#3706); a pointer
  is a parameter only where no other module can call the member.

  @EndToEnd
  Scenario: An unsafe instance method gives what .NET gives
    Given the C# method "public sealed class Filter { private readonly int[] _taps = { 1, 2, 3 }; private unsafe int Sum(int* p, int n) { int t = 0; for (int i = 0; i < n; i++) t += p[i] * this._taps[i]; return t; } public unsafe int Run(int[] a) { fixed (int* p = a) { return this.Sum(p, 3); } } } public static int F(int n) => new Filter().Run(new[] { n, 5, 6 });"
    When it is translated and node calls F(4)
    Then the result is 32

  @EndToEnd
  Scenario: The address of an element of a pointer is the pointer moved
    Given the C# method "private static unsafe int Sum(int* p, int n) { int t = 0; for (int i = 0; i < n; i++) t += p[i]; return t; } public static unsafe int F(int at) { int[] a = { 1, 2, 3, 5, 6 }; fixed (int* p = a) return Sum(&p[at], 2); }"
    When it is translated and node calls F(3)
    Then the result is 11

  Scenario: The address of a field is refused
    Given the file "C.cs" with content "public class C { private int _x; public unsafe int F() { fixed (int* p = &this._x) { return *p; } } }"
    When I run "polypiler translate C.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"

  Scenario: A public method with a pointer parameter is refused
    Given the file "C.cs" with content "public class C { public unsafe int F(int* p) { return *p; } }"
    When I run "polypiler translate C.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "as a parameter of a public method"

  Scenario: A pointer kept after its fixed block is refused in a class
    Given the file "C.cs" with content "public class C { private readonly int[] _a = { 1 }; public unsafe int F() { int* q = null; fixed (int* p = this._a) { q = p; } return *q; } }"
    When I run "polypiler translate C.cs --from csharp --to javascript --output out"
    Then the exit code is 3
    And stderr contains "a pointer outlives the block of its region"
