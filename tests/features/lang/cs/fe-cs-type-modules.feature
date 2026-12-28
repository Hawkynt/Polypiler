@Layer.core
Feature: C# sources of types without a static class

  A file that declares classes, records, structs, interfaces or enums and no static class imports as
  a module of these types, called after the first public one. One without any type is refused (#3640).

  Scenario: A file with one class imports
    Given the file "Counter.cs" with content "public sealed class Counter { int _n; public int Add(int by) { _n += by; return _n; } }"
    When I run "polypiler translate Counter.cs --from csharp --to javascript --output out"
    Then the exit code is 0
    And the file "out/CounterModule.mjs" contains "export class Counter"

  Scenario: A file whose only class is internal exports it
    Given the file "Bits.cs" with content "internal sealed class Bits { int _n; public int Next() => _n++; }"
    When I run "polypiler translate Bits.cs --from csharp --to javascript --output out"
    Then the exit code is 0
    And the file "out/BitsModule.mjs" contains "export class Bits"

  Scenario: A file without a type is refused
    Given the file "Empty.cs" with content "namespace N;"
    When I run "polypiler translate Empty.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a file that declares no class, struct, interface or enum"
