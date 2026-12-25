@EndToEnd @Layer.jvm
Feature: Loops that change their collection on the JVM
  A loop visits what its body adds and skips what its body removes, as in the source language (#3078).

  Scenario: A loop over a list of strings visits what it appends
    Given the JavaScript
      """
      export function f(n) { const a = ["a"]; let s = ""; for (const x of a) { s += x; if (a.length < n) a.push(x + "b"); } return s; }
      """
    When it is translated to JVM bytecode
    Then java prints "a aab aababb" for f of 1, 2 and 3, as node does
    And no class of it calls an iterator

  Scenario: A loop over a Map visits what it adds
    Given the JavaScript
      """
      export function f(n) { const m = new Map(); m.set(1, 1); let s = 0; for (const [k, v] of m) { s = s * 10 + k; if (k < n) m.set(k + 1, v); } return s; }
      """
    When it is translated to JVM bytecode
    Then java prints "1 12 123" for f of 1, 2 and 3, as node does

  Scenario: A loop over a Set goes on behind a key it moves to the end
    Given the JavaScript
      """
      export function f(n) { const m = new Set([1, 2, 3]); let s = 0; let c = 0; for (const k of m) { s = s * 10 + k; if (c < n) { ++c; m.delete(k); m.add(k); } } return s; }
      """
    When it is translated to JVM bytecode
    Then java prints "123 1231 12312 123123" for f of 0, 1, 2 and 3, as node does

  Scenario: A C# loop may remove keys of its dictionary
    Given the C# loop method "static int f(int n) { var d = new Dictionary<int, int>(); for (var i = 0; i < 5; ++i) d[i] = i; var s = 0; foreach (var kv in d) { s = s * 10 + kv.Key; if (kv.Key < n) d.Remove(kv.Key); } return s * 10 + d.Count; }"
    When it is translated to JVM bytecode
    Then java prints "12345 12344 12342" for f of 0, 1 and 3, as .NET does

  Scenario: A C# loop that inserts a key throws at the next step
    Given the C# loop method "static int f(int n) { var d = new Dictionary<int, int>(); d[1] = 1; var s = 0; foreach (var kv in d) { ++s; if (n > 0) d[2] = 2; } return s; }"
    When it is translated to JVM bytecode
    Then java prints "1 java.util.ConcurrentModificationException" for f of 0 and 1, as .NET throws

  Scenario: A map no loop changes stays a LinkedHashMap
    Given the JavaScript
      """
      export function f(n) { const m = new Map(); for (let i = 0; i < n; ++i) m.set(i, i * i); let s = 0; for (const [k, v] of m) s += v; return s; }
      """
    When it is translated to JVM bytecode
    Then the translation has no table class of its own
    And java prints "0 14" for f of 0 and 4, as node does

  Scenario: A C# loop that removes from its list in the last pass but one throws (#3077)
    Given the C# loop method "static int f(int n) { var l = new List<string> { "a", "b", "c" }; var s = 0; foreach (var x in l) { ++s; if (s == n) l.RemoveAt(0); } return s; }"
    When it is translated to JVM bytecode
    Then java prints "3 java.util.ConcurrentModificationException java.util.ConcurrentModificationException java.util.ConcurrentModificationException" for f of 0, 1, 2 and 3, as .NET throws

  Scenario: A C# loop that writes an element of its list throws at the next step (#3077)
    Given the C# loop method "static int f(int n) { var l = new List<string> { "a", "b", "c" }; var s = 0; foreach (var x in l) { s = s * 10 + x.Length; if (s == n) l[0] = "zz"; } return s; }"
    When it is translated to JVM bytecode
    Then java prints "111 java.util.ConcurrentModificationException java.util.ConcurrentModificationException" for f of 0, 1 and 111, as .NET throws

  Scenario: A list no loop changes stays an ArrayList (#3077)
    Given the C# loop method "static int f(int n) { var l = new List<string>(); for (var i = 0; i < n; ++i) l.Add("ab"); var s = 0; foreach (var x in l) s += x.Length; l.Clear(); return s; }"
    When it is translated to JVM bytecode
    Then the translation has no table class of its own
    And java prints "0 8" for f of 0 and 4, as .NET does
