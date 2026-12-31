@Layer.core
Feature: The types of the fields of a struct in C# sources

  A field of a type no struct of the IR can hold is refused by name, at the field (#3669).

  Scenario: A string in a struct is refused where it stands
    Given the file "Tag.cs" with content "public struct Tag { public string Name; public Tag(string n) { this.Name = n; } } public static class Tags { public static int F(int k) => k; }"
    When I run "polypiler translate Tag.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Tag.cs(1,28): error PLY1002: 'a field of the type string of a struct' is not supported yet"

  Scenario: A read-only struct with a string is a class of the module
    Given the file "Chunk.cs" with content "public readonly record struct Chunk(string Type, byte[] Data); public static class Png { public static int F(int k) { var c = new Chunk(\"IDAT\", new byte[k]); return c.Type.Length + c.Data.Length; } }"
    When I run "polypiler translate Chunk.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Png.cs" contains "class Chunk"

  Scenario: The default value of a struct with a string is refused
    Given the file "Chunk.cs" with content "public readonly record struct Chunk(string Type, int Size); public static class Png { public static int F(int k) { Chunk c = default; return c.Size + k; } }"
    When I run "polypiler translate Chunk.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "the default value of the struct Chunk, whose text or collection is null"

  @EndToEnd
  Scenario: A named constant of a struct is what its constructor gives
    Given the C# method "private readonly struct Ratio { public readonly int N, D; public Ratio(int n, int d) { N = n; D = d; } } private static readonly Ratio Half = new(1, 2); public static int F(int n) => Half.N * n + Half.D;"
    When it is translated and node calls F(3)
    Then the result is 5

  Scenario: A struct field that is written is refused
    Given the file "Snippet.cs" with content "public static class Snippet { private struct P { public int X; } private static P _p; public static int F(int n) { _p.X = n; return _p.X; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a static field of the type P"

  Scenario: A number that may be absent is held
    Given the file "Tag.cs" with content "public readonly record struct Tag(int? Size, int Kind); public static class Tags { public static int F(int k) => new Tag(k, 2).Kind; }"
    When I run "polypiler translate Tag.cs --from csharp --to csharp --output out"
    Then the exit code is 0
