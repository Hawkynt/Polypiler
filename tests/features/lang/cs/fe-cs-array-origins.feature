@Layer.core
Feature: References that walk an array in C# sources
  MemoryMarshal.GetArrayDataReference is the first element of an array, and Unsafe.Add an element behind another
  (#4281): each access is one of the array, checked where .NET checks nothing.

  @EndToEnd
  Scenario: An array is written and read through a reference to its start
    Given the C# method "public static int F(int n) { var a = new int[8]; ref var r = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(a); for (var i = 0; i < n; ++i) System.Runtime.CompilerServices.Unsafe.Add(ref r, i) = i * i; var s = 0; foreach (var x in a) s = s * 3 + x; return s; }"
    When it is translated and node calls F(5)
    Then the result is 2862

  Scenario: A reference into a span is refused
    Given the file "Other.cs" with content "public static class Other { public static int F(int n) { System.Span<int> s = stackalloc int[4]; ref var r = ref s[0]; return System.Runtime.CompilerServices.Unsafe.Add(ref r, n); } }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "Unsafe.Add of a reference other than one into an array"
