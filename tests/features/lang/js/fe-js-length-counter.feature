@Layer.core
Feature: JavaScript frontend: a loop over an array's length counts with an int
  A loop up to the length of an array counts with a 32-bit integer wherever the array lives, an array variable
  of the module as much as a constant table (#3844): the test re-reads the length before every step, and every
  array of a target holds its length in an int. A counter the body writes stays a double.

  Scenario: The counter over an array variable of the module is an int
    Given the file "l.mjs" with content "let N = [1, 2]; export function f() { let s = 0; for (let i = 0; i < N.length; ++i) s += N[i]; return s; }"
    When I run "polypiler translate l.mjs --from javascript --to csharp --output out"
    Then the exit code is 0
    And the file "out/l.cs" contains "int i = 0;"
    And the file "out/l.cs" contains "while (i < N.Length)"

  Scenario: A counter the body steps by a fraction stays a double
    Given the file "w.mjs" with content "let N = [1, 2, 3]; export function f() { let s = 0; for (let i = 0; i < N.length; ++i) { s += N[Math.floor(i)]; i += 0.5; } return s; }"
    When I run "polypiler translate w.mjs --from javascript --to csharp --output out"
    Then the exit code is 0
    And the file "out/w.cs" contains "double i = 0.0;"
