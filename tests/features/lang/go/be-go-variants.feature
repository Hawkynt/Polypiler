@EndToEnd @Layer.go
Feature: Go backend: values whose kind is known when the program runs
  A value of the dynamic type is an any that holds what Go has for its kind. A type switch tells the kind, a type
  assertion reads what it holds and panics for any other. The values are those of the interpreter, and of node.

  Scenario Outline: Values are made, asked for their kind and read
    Given the module of values <values>
    When it is translated to Go for "<profile>"
    Then every call gives what the interpreter gives

    Examples:
      | values                            | profile |
      | of every kind                     | go1.18  |
      | of every kind                     | go1.27  |
      | in every place                    | go1.18  |
      | in every place                    | go1.27  |
      | that hold one container or object | go1.18  |
      | that hold one container or object | go1.27  |
      | that hold objects of a hierarchy  | go1.18  |
      | that hold objects of a hierarchy  | go1.27  |
      | whose text may be missing         | go1.18  |
      | whose text may be missing         | go1.27  |

  Scenario: The package names the kinds Go has no type for, and only those it uses
    Given the module of values in every place
    When it is translated to Go for "go1.27"
    Then the package contains "type Null struct{}"
    And the package contains "type Undefined struct{}"
    And the package does not contain "type Date"
    And the package does not contain "type Currency"

  Scenario: A caller passes a text, a number or nothing to a function of JavaScript
    Given the JavaScript source "export function find(name) { const all = ['aes', 'des', '3way']; for (let i = 0; i < all.length; i++) if (all[i] === name) return i; return -1; } export function f(n) { return find(n > 2 ? 7 : 'des') * 10 + find('3way'); }"
    When it is translated to Go for "go1.27"
    Then f of 1 is "12"
    And f of 3 is "-8"
