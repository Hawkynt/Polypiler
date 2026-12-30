@Layer.core
Feature: Rented arrays in C# sources
  An array rented from ArrayPool<T>.Shared is a new array, and returning it is nothing (#3930).

  Scenario: A rented array is a new array
    Given the file "Snippet.cs" with content "using System; using System.Buffers; public static class Snippet { public static int F(int n) { var a = ArrayPool<int>.Shared.Rent(4); try { a[1] = n; return a[1] + 1; } finally { ArrayPool<int>.Shared.Return(a); } } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "new int[4]"
    And the file "out/Snippet.cs" contains "Caveats of the import: cs-rented-array."

  Scenario: A pool in a variable is refused
    Given the file "Snippet.cs" with content "using System; using System.Buffers; public static class Snippet { public static int F(int n) { var pool = ArrayPool<int>.Shared; return pool.Rent(n)[0]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "System.Buffers.ArrayPool<int>"
