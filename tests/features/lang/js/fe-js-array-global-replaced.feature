@Layer.core
Feature: JavaScript frontend: an array variable of the module that a statement replaces
  An array variable of the module holds a reference, as a JavaScript let does: an assignment gives it another
  Array, and a reader that took the old one keeps it (#3938). The C#, JavaScript, Python, Perl, Rust,
  Go and C++ (#4017) backends write it as a reassignable array; a backend without that form refuses the module by name.

  Scenario: A replaced array global is a reassignable static field in C#
    Given the file "s.mjs" with content "let N = [1, 2]; export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }"
    When I run "polypiler translate s.mjs --from javascript --to csharp --output out"
    Then the exit code is 0
    And the file "out/s.cs" contains "private static int[] N = new int[] { 1, 2 };"
    And the file "out/s.cs" contains "N = new int[] { 7 };"

  Scenario: A replaced array global is a let in JavaScript
    Given the file "s.mjs" with content "let N = [1, 2]; export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }"
    When I run "polypiler translate s.mjs --from javascript --to javascript --output out"
    Then the exit code is 0
    And the file "out/s.mjs" contains "let N = new Int32Array([1, 2]);"

  Scenario: A replaced array global is a vector in C++ and the alias keeps the old one
    Given the file "s.mjs" with content "let N = [1, 2]; export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }"
    When I run "polypiler translate s.mjs --from javascript --to cpp --output out"
    Then the exit code is 0
    And the file "out/s.cpp" contains "ply_g_n = {1, 2};"
    And the file "out/s.cpp" contains "ply_g_n = std::vector<std::int32_t>{7};"

  Scenario: A replaced array global is an assigned slice of the package in Go
    Given the file "s.mjs" with content "let N = [1, 2]; export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }"
    When I run "polypiler translate s.mjs --from javascript --to go --output out"
    Then the exit code is 0
    And the file "out/s.go" contains "= []int32{1, 2}"
    And the file "out/s.go" contains "n = []int32{7}"

  Scenario: A backend without the form refuses the replaced array global by name
    Given the file "s.mjs" with content "let N = [1, 2]; export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }"
    When I run "polypiler translate s.mjs --from javascript --to kotlin --output out"
    Then the exit code is 3
    And stderr contains "error PLY0174: the replaced array global N cannot be written by the kotlin backend yet"
