@EndToEnd @Layer.go
Feature: Go backend: sources of the tests of the frontends
  What the sources of the frontend tests showed when each was built as Go. A constant is converted to a type that does
  not hold it as the IR wraps it (#4512), nothing is declared that nothing reads (#4513), a package is never a program
  (#4514), the operands of a copied range run from the left (#4515), undefined is told from null (#4516), and two tests of
  one value around a flag are written so that the compiler does not join them wrongly (#4517). A list a function makes at
  every call is none a loop beside it goes over (#4521). A row of an array of arrays that may be missing is asked for null
  (#4523), one a list or a map holds as well (#4528), and so is every array where a module tells a null reference from an index outside an array (#4527).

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

  Scenario: The length of a missing row
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int i) { int[][] a = [[2], [1]]; a[1] = null; return a[i].Length; } }"
    When it is translated to Go
    Then the package contains "len(plyNotNilInt32s(a[i]))"
    And "F" of 0 is "1" and of 1 is "trap: null reference"

  Scenario: Rows that are never missing
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int i) { int[][] a = [[2], [1, 3]]; return a[i].Length * 10 + a[i][0]; } }"
    When it is translated to Go
    Then the package does not contain "plyNotNil"
    And "F" of 0 is "12" and of 1 is "21"

  Scenario: An element of a missing row
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int i) { int[][] a = [[2], null]; return a[i][0]; } }"
    When it is translated to Go
    Then "F" of 0 is "2" and of 1 is "trap: null reference"

  Scenario: An empty row is not a missing one
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int i) { int[][] a = [[], null]; return a[i].Length; } }"
    When it is translated to Go
    Then "F" of 0 is "0" and of 1 is "trap: null reference"

  Scenario: A store into a missing row comes behind what it calls
    Given the C# source "using System; using System.Collections.Generic; public static class S { static int _s; static int H(int x) { _s = _s * 10 + x; return 0; } public static int F(int n) { _s = 0; int[][] a = [[1, 2], null]; try { a[n][H(1)] = H(2); } catch (Exception) { return _s; } return _s + 1000; } }"
    When it is translated to Go
    Then "F" of 0 is "1012" and of 1 is "12"

  Scenario: A null array and an index outside it have clauses of their own
    Given the C# source "using System; using System.Collections.Generic; public static class S { static int[] M(int n) => n % 3 == 1 ? null : new int[] { 4, 5 }; public static int F(int n) { var a = M(n); try { return a[n]; } catch (NullReferenceException) { return -1; } catch (IndexOutOfRangeException) { return -2; } } }"
    When it is translated to Go
    Then the package contains "plyNotNilInt32s(a)[n]"
    And "F" of 0 is "4" and of 1 is "-1"
    And "F" of 2 is "-2" and of 4 is "-1"

  Scenario: A store into a null array has the clause of the null reference
    Given the C# source "using System; using System.Collections.Generic; public static class S { static int[] M(int n) => n % 3 == 1 ? null : new int[] { 4, 5 }; public static int F(int n) { var a = M(n); try { a[n] = 7; a[0]++; return a[0]; } catch (NullReferenceException) { return -1; } catch (IndexOutOfRangeException) { return -2; } } }"
    When it is translated to Go
    Then "F" of 0 is "8" and of 1 is "-1"
    And "F" of 2 is "-2" and of 3 is "-2"

  Scenario: An array tested for null is not asked again
    Given the C# source "using System; using System.Collections.Generic; public static class S { static int[] M(int n) => n % 3 == 1 ? null : new int[] { 4, 5 }; public static int F(int n) { var a = M(n); if (a == null) return -9; try { return a[n]; } catch (NullReferenceException) { return -1; } catch (IndexOutOfRangeException) { return -2; } } }"
    When it is translated to Go
    Then the package does not contain "plyNotNil"
    And "F" of 0 is "4" and of 1 is "-9"

  Scenario: A list beside an array has the clause of its own class
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int n) { var a = new List<int> { 1, 2, 3 }; var b = new int[] { 4, 5 }; try { return a[n] + b[n]; } catch (IndexOutOfRangeException) { return -1; } catch (ArgumentOutOfRangeException) { return -2; } } }"
    When it is translated to Go
    Then the package contains "*plyAt(&a, int(n))"
    And "F" of 0 is "5" and of 1 is "7"
    And "F" of 2 is "-1" and of 3 is "-2"

  Scenario: The length of a missing array of a list
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int i) { var l = new List<int[]> { new[] { 2 }, null }; return l[i].Length; } }"
    When it is translated to Go
    Then "F" of 0 is "1" and of 1 is "trap: null reference"

  Scenario: The value of a map that is no array
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int i) { var d = new Dictionary<int, int[]>(); d[0] = new[] { 2, 3 }; d[1] = null; return d[i].Length * 2; } }"
    When it is translated to Go
    Then "F" of 0 is "4" and of 1 is "trap: null reference"

  Scenario: Arrays of a list that are never missing
    Given the C# source "using System; using System.Collections.Generic; public static class S { public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3, 4 } }; return l[i].Length; } }"
    When it is translated to Go
    Then the package does not contain "plyNotNil"
    And "F" of 0 is "1" and of 1 is "2"

  Scenario: A missing array of one list says nothing of another
    Given the C# source "using System; using System.Collections.Generic; public static class S { static void P(List<int[]> a) => a.Add(null); public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3, 4 } }; var m = new List<int[]> { new[] { 5 } }; P(m); return l[i].Length * 10 + m[i].Length; } }"
    When it is translated to Go
    Then the package contains "len(l[i])"
    And "F" of 0 is "11" and of 1 is "trap: null reference"
