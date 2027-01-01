@Layer.core
Feature: JavaScript frontend: exported variables and exported values
  An exported variable of an ES module, and a value a CommonJS or UMD module hands out, is a public member
  of the translation, read or not (#3783). An exported let the module assigns later is a property an importer
  reads the current value of. An exported value the translation has no member for is warned about by name.

  Scenario: An unread exported const is a public table
    Given the file "a.mjs" with content "export const T = [3, 4]; export function run() { return 1; }"
    When I run "polypiler translate a.mjs --from javascript --to csharp --output out"
    Then the exit code is 0
    And the file "out/a.cs" contains "public static readonly int[] T = new int[] { 3, 4 };"
    And the file "out/a.cs" contains "public static int run() => 1;"

  Scenario: An exported let the module assigns later is a property an importer reads
    Given the file "b.mjs" with content "export let n = 1; export function bump() { n = n + 1; }"
    When I run "polypiler translate b.mjs --from javascript --to csharp --output out"
    Then the exit code is 0
    And the file "out/b.cs" contains "public static double n { get; private set; } = 1.0;"

  Scenario: A handed-out value no member holds is warned about by name
    Given the file "c.js" with content "const P = { a: [1] }; function run() { return 1; } module.exports = { P, run };"
    When I run "polypiler translate c.js --from javascript --to csharp --output out"
    Then the exit code is 0
    And stderr contains "warning PLY1108: export 'P' is not part of the translation"
    And the file "out/c.cs" contains "public static int run() => 1;"
