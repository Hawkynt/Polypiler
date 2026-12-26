@Layer.core
Feature: Generic classes in C# sources whose instantiations do not end
  A generic class that names itself with ever larger type arguments is refused by name (#3531).

  Scenario: A class that names itself with its own type argument
    Given the file "D.cs" with content "public sealed class Depth<T> { public int Go(int n) { if (n < 1) return 0; var d = new Depth<T>(); return d.Go(n - 1); } } public static class D { public static int F(int n) { var d = new Depth<int>(); return d.Go(n); } }"
    When I run "polypiler translate D.cs --from csharp --to csharp --output out"
    Then the exit code is 0

  Scenario: A class that names itself with an array of its type argument
    Given the file "D.cs" with content "public sealed class Depth<T> { public int Go(int n) { if (n < 1) return 0; var d = new Depth<T[]>(); return d.Go(n - 1); } } public static class D { public static int F(int n) { var d = new Depth<int>(); return d.Go(n); } }"
    When I run "polypiler translate D.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "the instantiations of 'Depth<T>' do not end"
