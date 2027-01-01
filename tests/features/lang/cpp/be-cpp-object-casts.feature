@EndToEnd @Layer.native
Feature: C++ casts the object where only a member of it is read
  A cast whose value is not kept is a cast of the object, which counts no reference. Behind a type test that held it tests
  nothing, unless the variable is given another object.

  Scenario Outline: A member behind a type test is read through a reference
    Given the storing module "class A { constructor(n) { this.n = n; } } class B extends A { constructor(n) { super(n); this.k = n + 1; } } function pick(a) { if (a instanceof B) return a.k * 10 + a.n; return a.n; } export function f(n) { if (n > 2) return pick(new B(n)); return pick(new A(n)); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "static_cast<B&>(*a).k"
    And the storing C++ has 0 "ply_cast"
    And "f" of the storing C++ gives 1 for 1 and 65 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A variable given another object behind the test is tested again
    Given the storing module "class A { constructor(n) { this.n = n; } } class B extends A { constructor(n) { super(n); this.k = n + 1; } } function pick(a, b) { if (a instanceof B) { a = b; return a.k; } return a.n; } export function f(n) { if (n > 2) return pick(new B(n), new B(7)) | 0; return pick(new A(n), new B(7)) | 0; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 2 "dynamic_cast<B*>(a.get())"
    And "f" of the storing C++ gives 1 for 1 and 8 for 5
