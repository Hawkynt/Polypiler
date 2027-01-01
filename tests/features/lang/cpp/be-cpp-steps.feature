@EndToEnd @Layer.native
Feature: C++ steps a variable where its value is used
  A step whose value is used is the operator of C++ where that cannot overflow, and a call that computes
  modulo 2^32 or 2^64 for a signed integer of that width; neither is a lambda.

  Scenario Outline: A step of an unsigned variable is the operator
    Given the stepping C# function "static uint F(uint a, uint b) { uint x = a; uint old = x++ * 10u; return old + x * b; }"
    When the steps are translated to C++ for "<profile>" and compiled with g++
    Then the stepping C++ contains "x++"
    And the stepping C++ does not contain "[&]"
    And the stepping program prints "45" for 4 and 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A step of a signed variable wraps around
    Given the stepping C# function "static long F(int a, int b) { int x = a; long old = x++; return old + x + b; }"
    When the steps are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the stepping C++ contains "ply_post_inc(x)"
    And the stepping C++ does not contain "x++"
    And the stepping program prints "4" for 2147483647 and 5

  Scenario: A checked step that overflows leaves the variable as it was
    Given the stepping C# function "static int F(int a, int b) { int x = a; try { b = checked(x++); } catch (System.OverflowException) { return x - b; } return x + b; }"
    When the steps are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the stepping C++ contains "std::exchange(x, "
    And the stepping program prints "2147483640" for 2147483647 and 7

  Scenario Outline: A step of a static field gives the value and keeps the field
    Given the stepping C# function "static int F(int a, int b) { return Next() * 100 + Next() * 10 + a + b; } private static int _n; private static int Next() => ++_n;"
    When the steps are translated to C++ for "<profile>" and compiled with g++
    Then the stepping C++ contains "ply_pre_inc(ply_g_n)"
    And the stepping program prints "127" for 3 and 4

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A static field that is given a step of itself is stepped first
    Given the stepping C# function "static uint F(uint a, uint b) { _n += a; _n = _n++ * b; return _n; } private static uint _n;"
    When the steps are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the stepping C++ contains "ply_g_n++"
    And the stepping program prints "12" for 3 and 4

  Scenario: A checked step of a static field that overflows leaves the field as it was
    Given the stepping C# function "static int F(int a, int b) { _n += a; try { b = checked(_n++); } catch (System.OverflowException) { return _n - b; } return _n + b; } private static int _n;"
    When the steps are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the stepping C++ contains "std::exchange(ply_g_n, "
    And the stepping program prints "2147483640" for 2147483647 and 7

  Scenario Outline: A step of a field is the operator on it
    Given the storing module "class R { constructor(d) { this.d = d; this.pos = 0; } next() { return this.d[this.pos++]; } } export function f(n) { const r = new R([n & 255, 2, 3]); return r.next() * 100 + r.next() * 10 + r.pos; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 0 "shared_from_this()"
    And the storing C++ contains "this->pos++"
    And "f" of the storing C++ gives 22 for 0 and 522 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A field that is given a step of itself keeps the order of the source
    Given the storing module "class C { constructor(n) { this.x = n; } own() { this.x = this.x++ * 2; return this.x; } } export function f(n) { return new C(n).own(); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "step0("
    And "f" of the storing C++ gives 0 for 0 and 10 for 5
