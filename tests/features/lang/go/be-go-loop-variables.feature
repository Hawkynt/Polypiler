@EndToEnd @Layer.go
Feature: Go backend: loop variables closures capture
  Every pass of a JavaScript for with let has counters of its own. The expected values are those node v22.24.0 gave.

  Scenario Outline: Closures keep the counters of their pass
    Given the JavaScript loops whose counters closures capture
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.21  |
      | go1.27  |

  Scenario: A counter beside the one of the clause is copied
    Given the JavaScript source "export function f(n) { const fs = []; for (let i = 0, j = 10; i < (n | 0); i++) fs.push(() => i * 100 + j); return fs.length > 0 ? fs[0]() : 0; }"
    When it is translated to Go for "go1.27"
    Then the package contains "i := i"

  Scenario: A written counter is refused below go1.22
    Given the JavaScript source "export function f(n) { const fs = []; for (let i = 0; i < (n | 0); i++) { fs.push(() => i * 100); i++; } return fs.length > 0 ? fs[0]() : 0; }"
    When it is checked for Go "go1.21"
    Then it is refused with "PLY2160"
