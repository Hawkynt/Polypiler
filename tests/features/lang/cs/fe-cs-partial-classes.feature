@Layer.core
Feature: Partial classes in C# sources

  A class whose source has several parts, in one file or more, is one class of the module (#3684).

  Scenario: A class of two parts is one class
    Given the file "Gain.cs" with content "public sealed partial class G { private int _t = 1; public int At(int i) => _t + i; } public partial class G { public G(int a) { _t = a; } } public static class Gain { public static int F(int n) => new G(n).At(1); }"
    When I run "polypiler translate Gain.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Gain.cs" contains "public sealed class G"

  Scenario: A partial method is refused by name
    Given the file "Gain.cs" with content "public partial class G { partial void M(); public int At(int i) { M(); return i; } } public static class Gain { public static int F(int n) => new G().At(n); }"
    When I run "polypiler translate Gain.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a partial method"
