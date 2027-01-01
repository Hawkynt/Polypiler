@EndToEnd @Layer.native
Feature: C++ passes the array an operand named in its turn
  An array, a list or a map read from a field, a global or an element is passed as the one that stood there when its
  turn came, also where a later operand puts another one there by a call whose target is only known when it runs.

  Scenario Outline: A virtual call beside an array of a field that it replaces
    Given the kept class "class Swap { public byte[] A = new byte[4]; public virtual int Next(int n) { this.A = new byte[n]; return n; } } sealed class Twice : Swap { public override int Next(int n) { this.A = new byte[2 * n]; return n; } } static int Arr(byte[] m, int k) => m.Length * 10 + k; public static int F(int n) { Swap s = new Twice(); return Arr(s.A, s.Next(n)); }"
    When the kept class is translated to C++ with "--profile <profile>"
    Then "F" of the kept C++ gives 43 for 3 and 40 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A function value beside an array of a field that it replaces
    Given the kept class "sealed class Box { public int[] A = new int[4]; } static int Arr(int[] m, int k) => m.Length * 10 + k; public static int F(int n) { var s = new Box(); Func<int, int> f = k => { s.A = new int[k]; return k; }; return Arr(s.A, f(n)); }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 43 for 3 and 40 for 0

  Scenario: A store evaluates the array before a value that replaces it
    Given the kept class "class Swap { public int[] A = new int[2]; public virtual int Next(int n) { this.A = new int[n + 2]; return n; } } public static int F(int n) { var s = new Swap(); var old = s.A; s.A[1] = s.Next(n); return old[1] * 10 + s.A.Length; }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then "F" of the kept C++ gives 35 for 3 and 2 for 0

  Scenario: A virtual call that replaces another field holds nothing
    Given the kept class "class Swap { public byte[] A = new byte[4]; public byte[] B = new byte[6]; public virtual int Next(int n) { this.A = new byte[n]; return n; } } static int Arr(byte[] m, int k) => m.Length * 10 + k; public static int F(int n) { var s = new Swap(); return Arr(s.B, s.Next(n)); }"
    When the kept class is translated to C++ with "--profile cpp/cpp20"
    Then the kept C++ does not contain 'held_'
    And "F" of the kept C++ gives 63 for 3 and 60 for 0
