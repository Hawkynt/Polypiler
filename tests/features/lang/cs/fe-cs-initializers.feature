@Layer.core
Feature: Initializers of static fields in C# sources
  The C# frontend computes an initializer the IR cannot hold in a function of the module (#3110).

  Scenario: A list passed as a span in an initializer is imported
    Given the file "Snippet.cs" with content "using System; public static class Snippet { private static readonly byte[] G = Make(2, [1, 2]); private static byte[] Make(int n, ReadOnlySpan<byte> x) { var r = new byte[n]; for (var i = 0; i < n; ++i) r[i] = x[i]; return r; } public static int F(int i) => G[i]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "_initial()"

  Scenario: Such an initializer that reads state is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { private static byte[] A = [1]; private static readonly byte[] G = Copy(A); private static byte[] Copy(ReadOnlySpan<byte> x) => x.ToArray(); public static int F(int i) => ++A[0] + G[i]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "an initializer of G that needs a function of its own and reads or writes a static field"
