@Layer.core
Feature: Check a project

  polypiler check says which functions of a source translate and what keeps the others from it, without writing anything (#4571).

  Scenario: Two refusals in two files are both reported
    Given the file "p/A.cs" with content "public static class A { public static int F(int x) { top: ++x; if (x < 9) goto top; return x; } }"
    And the file "p/B.cs" with content "public static class B { public static decimal F(decimal x) => x; }"
    When I run "polypiler check p --from csharp"
    Then the exit code is 3
    And stdout contains "2 functions: 0 translate, 2 refused, 0 not checked"
    And stderr contains "p/A.cs(1,75): error PLY1002"
    And stderr contains "p/B.cs(1,39): error PLY1002"

  Scenario: Nothing is written
    Given the file "p/A.cs" with content "public static class A { public static int F(int x) => x; }"
    When I run "polypiler check p --from csharp --to go"
    Then the exit code is 0
    And stdout contains "1 function: 1 translate, 0 refused, 0 not checked"
    And the file "out" does not exist

  Scenario: What the target refuses is told apart from what the import refuses
    Given the file "p/A.cs" with content "public static class A { public static int F(System.Span<int> x) => x[0]; public static decimal G(decimal x) => x; }"
    When I run "polypiler check p --from csharp --to powerbasic"
    Then the exit code is 3
    And stdout contains "PLY1250 (backend) blocks 1 function"
    And stdout contains "PLY1002 (frontend) blocks 1 function"

  Scenario: Source that does not compile leaves the rest unchecked
    Given the file "p/A.cs" with content "public static class A { public static int F() => y; public static int G() => 1; }"
    When I run "polypiler check p --from csharp --to go"
    Then the exit code is 4
    And stdout contains "2 functions: 0 translate, 1 refused, 1 not checked"
    And stderr contains "error PLY1000"

  Scenario: A type of .NET outside the core library blocks the functions that use it alone
    Given the file "p/A.cs" with content "using System.Numerics; public static class A { public static int F(int x) => (int)(new BigInteger(x) * 2); public static int G(int x) => x + 1; }"
    When I run "polypiler check p --from csharp --to javascript"
    Then the exit code is 3
    And stdout contains "2 functions: 1 translate, 1 refused, 0 not checked"
    And stderr contains "error PLY1002: 'System.Numerics.BigInteger'"
