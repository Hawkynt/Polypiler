@Layer.core
Feature: References that walk an array in C# sources
  MemoryMarshal.GetArrayDataReference is the first element of an array, and Unsafe.Add an element behind another
  (#4281): each access is one of the array, checked where .NET checks nothing. A function handed such a
  reference takes the array and the index of the element (#4295), and a block read as a vector and written is copied (#4318).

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

  @EndToEnd
  Scenario: A match is copied by a function that is handed the place it goes to
    Given the C# method "private static void Copy(ref byte d, int distance, int length) { ref var s = ref System.Runtime.CompilerServices.Unsafe.Subtract(ref d, distance); for (var i = 0; i < length; ++i) System.Runtime.CompilerServices.Unsafe.Add(ref d, i) = System.Runtime.CompilerServices.Unsafe.Add(ref s, i); } public static int F(int n) { var a = new byte[8]; a[0] = 1; a[1] = 2; Copy(ref System.Runtime.CompilerServices.Unsafe.Add(ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(a), 2), 2, n); var r = 0; foreach (var x in a) r = r * 3 + x; return r; }"
    When it is translated and node calls F(5)
    Then the result is 4098

  Scenario: A variable handed to a function that walks an array is refused
    Given the file "Other.cs" with content "public static class Other { private static int At(ref int x, int i) => System.Runtime.CompilerServices.Unsafe.Add(ref x, i); public static int F(int n) => At(ref n, 0); }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "a reference other than one into an array, handed to At, which walks it"

  @EndToEnd
  Scenario: Sixteen bytes are copied through a vector
    Given the C# method "public static int F(int n) { var a = new byte[40]; for (var i = 0; i < 16; ++i) a[i] = (byte)(i + 1); ref var r = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(a); System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref r, n), System.Runtime.CompilerServices.Unsafe.ReadUnaligned<System.Runtime.Intrinsics.Vector128<byte>>(ref r)); return System.BitConverter.IsLittleEndian ? a[n] + 100 * a[n + 15] : 0; }"
    When it is translated and node calls F(20)
    Then the result is 1601

  Scenario: A vector in a variable is refused
    Given the file "Other.cs" with content "public static class Other { public static int F(int n) { var a = new byte[40]; var v = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<System.Runtime.Intrinsics.Vector128<byte>>(ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(a)); return n; } }"
    When I run "polypiler translate Other.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
    And stderr contains "Vector128"
