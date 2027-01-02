@Layer.core
Feature: CSharp backend: frozen Arrays are read-only at the boundary
  A frozen Array the module lets out (#3753) is a property or a method of a read-only type in front of the
  writable member the module's own code keeps using (#3754): IReadOnlyList<T> at every level from .NET
  Framework 4.5 on, a ReadOnlyCollection<T> around one level before it. The writes the frontend made on the
  promise that no caller passes such an Array back are then no warning. Nested rows before 4.5, which no form
  types without a copy, keep the boundary untyped and each write the warning PLY1109.

  Scenario: gost's public S-box field is read-only
    Given the file "g.js" with content "'use strict'; class G { constructor() { /** @type {number[][]} */ this.GOST_SBOXES = Object.freeze([Object.freeze([4, 10]), Object.freeze([14, 11])]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.GOST_SBOXES[1][0]; } } function make() { return new G(); }"
    When I run "polypiler translate g.js --from javascript --to csharp --output out"
    Then the exit code is 0
    And the file "out/g.cs" contains "public global::System.Collections.Generic.IReadOnlyList<global::System.Collections.Generic.IReadOnlyList<int>> GOST_SBOXES => this.GOST_SBOXESMutable;"
    And stderr does not contain "PLY1109"

  Scenario: A profile that cannot type nested rows warns of each write
    Given the file "g.js" with content "'use strict'; class G { constructor() { /** @type {number[][]} */ this.GOST_SBOXES = Object.freeze([Object.freeze([4, 10]), Object.freeze([14, 11])]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.GOST_SBOXES[1][0]; } } function make() { return new G(); }"
    When I run "polypiler translate g.js --from javascript --to csharp --profile net2.0 --output out"
    Then the exit code is 0
    And stderr contains "warning PLY1109: a store into an element of 's', into which outside code may pass a frozen Array: the frozen case is not enforced on this target"
    And the file "out/g.cs" contains "public global::System.Collections.Generic.List<int[]> GOST_SBOXES;"

  Scenario: An exported frozen Array is read-only
    Given the file "t.mjs" with content "export const T = Object.freeze([1, 2]); /** @param {number[]} s */ export function t(s) { s[0] = 5; return s[0] + T[1]; }"
    When I run "polypiler translate t.mjs --from javascript --to csharp --output out"
    Then the exit code is 0
    And the file "out/t.cs" contains "public static global::System.Collections.Generic.IReadOnlyList<int> T => TMutable;"
    And stderr does not contain "PLY1109"
