@Layer.core
Feature: Translate a folder

  polypiler translate takes files and folders of one source language (#4569).

  Scenario: A folder of two C# files becomes one Go package
    Given the file "p/A.cs" with content "public static class A { public static int F() => B.N; }"
    And the file "p/B.cs" with content "public static class B { public const int N = 7; }"
    When I run "polypiler translate p --from csharp --to go --output out"
    Then the exit code is 0
    And the file "out/polypiler.manifest.json" contains "p/A.cs"
    And the file "out/polypiler.manifest.json" contains "p/B.cs"

  Scenario: A folder without sources is refused
    Given the file "q/readme.txt" with content "x"
    When I run "polypiler translate q --from csharp --to go --output out"
    Then the exit code is 1
    And stderr contains "PLY0004"
    And stderr contains ".cs"
    And the file "out/polypiler.manifest.json" does not exist

  Scenario: What a build wrote and what --exclude names is left out
    Given the file "p/A.cs" with content "public static class A { public static int F() => 7; }"
    And the file "p/obj/A.cs" with content "public static class A { }"
    And the file "p/Tests/ATests.cs" with content "public static class A { }"
    When I run "polypiler translate p --exclude Tests --from csharp --to go --output out"
    Then the exit code is 0

  Scenario: A language whose frontend takes one file names the second
    Given the file "p/a.py" with content "def f(a: int) -> int:\n    return a\n"
    And the file "p/b.py" with content "def g(a: int) -> int:\n    return a\n"
    When I run "polypiler translate p --from python --to go --output out"
    Then the exit code is 2
    And stderr contains "'python' takes one file; 'p/b.py'"
    And the file "out/polypiler.manifest.json" does not exist
