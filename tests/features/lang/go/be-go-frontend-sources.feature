@EndToEnd @Layer.go
Feature: Go backend: sources of the tests of the frontends
  What the sources of the frontend tests showed when each was built as Go. A constant is converted to a type that does
  not hold it as the IR wraps it (#4512), nothing is declared that nothing reads (#4513), a package is never a program
  (#4514), the operands of a copied range run from the left (#4515), undefined is told from null (#4516), and two tests of
  one value around a flag are written so that the compiler does not join them wrongly (#4517). A list a function makes at
  every call is none a loop beside it goes over (#4521).

  Scenario: The highest bit of a negative number
    Given the Kotlin source "fun f(a: Int): Int = Integer.highestOneBit(a)"
    When it is translated to Go
    Then the package contains "uint32(2147483648)"
    And the package does not contain "-2147483648"
    And "f" of -1 is "-2147483648" and of 12 is "8"

  Scenario: A constant that fits is written as before
    Given the Kotlin source "fun f(a: Int): Int = Integer.numberOfTrailingZeros(8) + a"
    When it is translated to Go
    Then the package does not contain "4294967"
    And "f" of 5 is "8" and of -3 is "0"

  Scenario: A constructor that only throws builds
    Given the C# source "using System; public static class S { private sealed class C { public C(int n) => throw new InvalidOperationException(\"new \" + n); } public static string F(int n) { try { if (n > 0) new C(n); } catch (Exception e) { return e.Message; } return \"none\"; } }"
    When it is translated to Go
    Then the package does not contain "c := &C{}"
    And "F" of 1 is "new 1" and of 0 is "none"

  Scenario: The result nothing takes is not declared, and what gives it is still evaluated
    Given the Kotlin source "fun f(a: Int): Int { var n = 0; runCatching { n += 10 / a; n }.getOrDefault(++n); return n }"
    When it is translated to Go
    Then the package does not contain "runCatchingResult"
    And "f" of 1 is "11" and of 0 is "1"

  Scenario: A module called main is a package others import
    Given the JavaScript source "export function f(x) { return (x | 0) + 1; }" of "main.js"
    When it is translated to Go
    Then the package contains "package main_"
    And "f" of 2 is "3" and of -1 is "0"

  Scenario: Another name stays
    Given the JavaScript source "export function f(x) { return (x | 0) + 1; }" of "domain.js"
    When it is translated to Go
    Then the package contains "package domain"
    And "f" of 2 is "3" and of -1 is "0"

  Scenario: The calls of a copied range run from the left
    Given the C# source "using System; public static class S { static int _calls; static byte[] Made(byte[] a) { _calls = _calls * 10 + 7; return a; } static int N(int n) { _calls++; return n; } static void G(byte[] a, byte[] t, int n) { Array.Copy(Made(a), Made(t), N(n)); } public static int F(int n) { _calls = 0; var t = new byte[6]; G(new byte[] { 1, 2, 3, 4 }, t, n); return _calls * 100 + t[0] * 10 + t[2]; } }"
    When it is translated to Go
    Then "F" of 1 is "7810" and of 3 is "7813"

  Scenario: The operands of a copied range without effects stay in place
    Given the C# source "using System; public static class S { static void G(byte[] a, byte[] t, int n) => Array.Copy(a, 1, t, 2, n); public static int F(int n) { var t = new byte[6]; G(new byte[] { 1, 2, 3, 4 }, t, n); return t[2] * 100 + t[4]; } }"
    When it is translated to Go
    Then the package contains "copy(t[2:2+n:len(t)], a[1:1+n:len(a)])"
    And "F" of 1 is "200" and of 3 is "204"

  Scenario: undefined is told from null
    Given the JavaScript source "export function f(n) { let x = 1; if (n > 0) x = null; if (n > 1) x = undefined; return String(x) + typeof x + String(x === null) + String(x === undefined) + String(x == null); }" of "snippet.js"
    When it is translated to Go
    Then "f" of 1 is "nullobjecttruefalsetrue" and of 2 is "undefinedundefinedfalsetruetrue"

  Scenario: null alone stays a pointer
    Given the JavaScript source "export function f(n) { let x = 1; if (n > 0) x = null; return x === null ? 'null' : String(x * 2); }" of "snippet.js"
    When it is translated to Go
    Then the package contains "x == nil"
    And the package does not contain "Missing"
    And "f" of 1 is "null" and of 0 is "2"

  Scenario: A when clause that writes the operand
    Given the C# source "public static class S { public static int F(int n) => n switch { > 5 when n++ > 7 => 1, 6 => 2, 7 => 3, _ => n }; }"
    When it is translated to Go
    Then the package contains "golang 1.18 to 1.27"
    And "F" of 3 is "3" and of 8 is "1"

  Scenario: A when clause that writes the operand, for the oldest Go
    Given the C# source "public static class S { public static int F(int n) => n switch { > 5 when n++ > 7 => 1, 6 => 2, 7 => 3, _ => n }; }"
    When it is translated to Go for "go1.18"
    Then the package contains "golang 1.18 to 1.27"
    And "F" of 5 is "5" and of 7 is "3"

  Scenario: Tests of two values stay as they are
    Given the C# source "public static class S { static int G(int c, int d) { var t = c > 5; if (t) { t = d > 7; d--; } if (t) return 1; return d; } public static int F(int n) => G(n, 9) * 100 + G(n, 3); }"
    When it is translated to Go
    Then the package does not contain "golang"
    And "F" of 3 is "903" and of 6 is "102"

  Scenario: A list plus a list
    Given the Kotlin source "fun f(a: Int): String = (listOf(a) + listOf(2, 3)).joinToString()"
    When it is translated to Go
    Then "f" of 3 is "3, 2, 3" and of -1 is "-1, 2, 3"

  Scenario: A list plus itself
    Given the Kotlin source "fun f(a: Int): String { val l = mutableListOf(a, 5); val r = l + l; l.add(7); return r.joinToString() + l.size }"
    When it is translated to Go
    Then "f" of 1 is "1, 5, 1, 53" and of 2 is "2, 5, 2, 53"

  Scenario: A set plus a set
    Given the Kotlin source "fun f(a: Int): String = (setOf(4, 1) + setOf(a, 9)).joinToString()"
    When it is translated to Go
    Then "f" of 1 is "4, 1, 9" and of 2 is "4, 1, 2, 9"

  Scenario: Builders filled from other collections
    Given the Kotlin source "fun f(a: Int): String = buildSet { addAll(setOf(3, a)); addAll(listOf(1, 2)) }.toString() + buildMap<Int, Int> { putAll(mapOf(a to 1, 8 to 2)); put(8, a) }"
    When it is translated to Go
    Then "f" of 1 is "[3, 1, 2]{1=1, 8=1}" and of 5 is "[3, 5, 1, 2]{5=1, 8=5}"
