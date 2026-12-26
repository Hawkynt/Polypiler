@EndToEnd @Layer.native
Feature: C++ writes a text as a literal where a string is expected
  A constant string is a literal where its place is a std::string already. One that holds a NUL, or that has
  nothing beside it that is a std::string, names its type.

  Scenario Outline: A text that is assigned, compared, joined and returned is a literal
    Given the literal module "function pick(n) { let s = 'even'; if (n % 2 !== 0) s = 'odd'; return s; } export function f(n) { n = n | 0; const s = pick(n); return s === 'odd' ? ('<' + s + '>').length : s.length + 10; }"
    When the literal module is translated to C++ with "--profile <profile>"
    Then the literal C++ does not contain 'std::string("'
    And "f" of the literal C++ gives 5 for 3 and 14 for 4

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A text that holds a NUL keeps its length
    Given the literal module "function pick(n) { let s = 'a'; if (n > 0) s = 'a\u0000bc'; return s; } export function f(n) { return pick(n | 0).length; }"
    When the literal module is translated to C++ with "--profile cpp/cpp20"
    Then the literal C++ contains 'std::string("a\000bc", 4)'
    And "f" of the literal C++ gives 4 for 1 and 1 for 0

  Scenario: A text goes to places that may be null, and is the message of an error
    Given the literal module "class A { constructor(name) { this.name = name; this.kind = null; } mark() { this.kind = 'kind'; } } function size(s) { return s === null ? 100 : s.length; } export function f(n) { n = n | 0; const a = new A(n > 0 ? 'made' : null); if (n > 1) a.mark(); let r = size(a.name) + size(a.kind) + size('three') + size(null); if (a.kind === 'kind') r += 1000; try { if (n > 2) throw new Error('a message'); } catch (e) { r += e.message.length * 10000; } return r; }"
    When the literal module is translated to C++ with "--profile cpp/cpp20"
    Then "f" of the literal C++ gives 91113 for 3 and 305 for 0
