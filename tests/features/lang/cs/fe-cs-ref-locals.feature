@Layer.core
Feature: ref variables of elements in C# sources
  A ref variable names an element of an array or a span (#4222): the array and the index are evaluated once, where
  the variable is declared, and every read and write reaches the element.

  @EndToEnd
  Scenario: The variable stays with its element when the index changes
    Given the C# method "public static int F(int i) { var t = new int[4]; ref var p = ref t[i]; i = 0; p += 5; p++; return t[0] * 100 + t[2] * 10 + i; }"
    When it is translated and node calls F(2)
    Then the result is 60

  @EndToEnd
  Scenario: The hash table of a compressor on the stack
    Given the C# method "public static int F(int i) { System.Span<int> table = stackalloc int[8]; table.Clear(); var r = 0; for (var at = 0; at < i; ++at) { ref var slot = ref table[at * 5 & 7]; var distance = at - slot; slot = at; r = r * 3 + distance; } return r; }"
    When it is translated and node calls F(11)
    Then the result is 44276

  @EndToEnd
  Scenario: A loop by reference writes the elements
    Given the C# method "public static int F(int n) { System.Span<int> t = stackalloc int[4]; foreach (ref var x in t) x += n; int s = 0; foreach (var x in t) s += x; return s; }"
    When it is translated and node calls F(3)
    Then the result is 12

  @EndToEnd
  Scenario: A loop over a field of a cursor keeps the array it began with
    Given the C# method "public ref struct Walk(int[] data) { public int[] Data = data; public void Move() { this.Data = [9, 8, 7]; } } public static int F(int n) { var w = new Walk([1, 2, 3, 4]); var r = 0; foreach (var x in w.Data) { if (x == 2) w.Move(); r = r * 7 + x; } return r * 10 + w.Data.Length; }"
    When it is translated and node calls F(0)
    Then the result is 4663

  Scenario: A method that writes a span field of a cursor is refused
    Given the file "Spans.cs" with content "public ref struct Walk(System.Span<int> data) { public System.Span<int> Data = data; public void Move() { this.Data = this.Data[1..]; } } public static class Loops { public static int F(int n) { var w = new Walk([1, 2, 3, 4]); foreach (var x in w.Data) w.Move(); return w.Data.Length; } }"
    When I run "polypiler translate Spans.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"

  Scenario: A loop by reference over strings is refused
    Given the file "Texts.cs" with content "public static class Texts { public static int F(int i) { System.Span<string> t = new string[2]; foreach (ref var x in t) x = string.Empty; return i; } }"
    When I run "polypiler translate Texts.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "Span<string>"

  Scenario: A ref variable that is given another place is refused
    Given the file "Other.cs" with content "public static class Other { public static int F(int i) { var t = new int[4]; ref var p = ref t[i]; p = ref t[0]; return p; } }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "a ref variable that names another place"
