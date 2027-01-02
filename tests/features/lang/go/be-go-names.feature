@EndToEnd @Layer.go
Feature: Go backend: names
  Go exports a function by the case of its first letter, so two functions of the source can have one
  Go name (#3096). The one the source calls so keeps it; where none is called so, nothing tells a
  caller which one it is, and the module is refused, unless the names differ in the underscores at their
  end alone, as a frontend writes them (#4923): the shortest keeps the name. go vet holds a method named as one of Go's own
  interfaces to the signature of that interface, so such a method takes another name (#3199), and Go
  refuses a variable nothing reads, also beside a read one of its name (#3200).

  Scenario: Two functions that differ in the case of a letter are two Go functions
    Given the C# source "public static class S { public static int fFunc(int a) => a + 1; public static int FFunc(int a) => fFunc(a) * 10; }"
    When it is translated to Go
    Then the package contains "func FFunc(a int32) int32 {"
    And the package contains "func FFunc2(a int32) int32 {"
    And "FFunc" of 2 is 30 and of 3 is 40
    And "fFunc" of 2 is 3 and of 3 is 4

  Scenario: Two functions that differ in an underscore at the end are two Go functions
    Given the C# source "public static class S { public static int get_id_(int a) => -a; public static int get_id(int a) => a; }"
    When it is translated to Go
    Then the package contains "func GetID(a int32) int32 {"
    And the package contains "func GetID2(a int32) int32 {"
    And "get_id" of 5 is 5 and of 6 is 6
    And "get_id_" of 5 is -5 and of 6 is -6

  Scenario: Two functions neither of which has the Go name are refused
    Given the C# source "public static class S { public static int get_id(int a) => a; public static int getId(int a) => -a; }"
    When it is checked for Go
    Then it is refused with "PLY2172"

  Scenario: A method named as one of Go's interfaces takes a name go vet accepts
    Given the C# source "public class R { private int _at; public int ReadByte() { this._at += 3; return this._at; } public long Seek(long at, int from) { this._at = (int)at + from; return this._at; } } public static class S { public static int F(int k) { var r = new R(); r.Seek(k, 4); return r.ReadByte() + r.ReadByte(); } }"
    When it is translated to Go
    Then the package contains "func (r *R) ReadByte_() int32 {"
    And the package contains "func (r *R) Seek_(at int64, from int32) int64 {"
    And "F" of 1 is 19 and of 2 is 21

  Scenario: A method with a name of Go's whose signature go vet does not ask about keeps it
    Given the C# source "public class R { private int _at; public int Seek(int at) { this._at += at; return this._at; } } public static class S { public static int F(int k) { var r = new R(); r.Seek(k); return r.Seek(4); } }"
    When it is translated to Go
    Then the package contains "func (r *R) Seek(at int32) int32 {"
    And "F" of 1 is 5 and of 2 is 6

  Scenario: A loop variable nothing reads builds beside one of its name
    Given the C# source "public static class S { static int Two(int[] c) { c[0] += 2; return c[0]; } public static int F(int k) { var d = new byte[k]; for (var i = 0; i < k; ++i) d[i] = (byte)(i + 1); var s = 0; var c = new int[1]; foreach (var x in d) s += x; foreach (var x in d) s += Two(c); return s; } }"
    When it is translated to Go
    Then "F" of 0 is 0 and of 3 is 18
