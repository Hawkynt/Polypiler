@EndToEnd @Layer.go
Feature: Go backend: classes
  A class is a struct held through a pointer that embeds the struct of its base class. A method some
  class overrides is reached through the interface the object holds of itself, every other one directly.
  The values are .NET's, of the C# compiler's build of the same source.

  Scenario Outline: A hierarchy runs as .NET runs it
    Given the C# classes of the hierarchy
    When they are translated to Go for "<profile>"
    Then the package contains "type accountMethods interface"
    And every call gives what .NET gives
    And what ran before a call on null failed is what the IR states

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A method nothing overrides needs no dispatch
    Given the C# source "public class A { public int X; public int Get() => this.X; } public static class S { public static int F() { var a = new A(); a.X = 3; return a.Get(); } }"
    When it is translated to Go for "go1.27"
    Then the package contains "func (a *A) Get() int32"
    And the package does not contain "self"

  Scenario: A method keeps its name where the setter of a property wants it
    Given the C# source "public class A { public int K; public int Key { get => this.K; set => this.K = value; } } public class B : A { public void SetKey(int k) => this.K = 2 * k; public void SetKey2(int k) => this.K = 3 * k; } public static class S { public static int F() { var b = new B(); b.SetKey(1); b.SetKey2(2); b.Key = 3; return b.Key; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "func (b *B) SetKey(k int32)"
    And the package contains "func (b *B) SetKey2(k int32)"
    And the package contains "func (a *A) SetKeyProperty(value int32)"

  Scenario: A method that gives a lazy sequence is a method that gives an iterator
    Given the C# source "public class A { public System.Collections.Generic.IEnumerable<int> M() { yield return 1; } } public static class S { public static int F() { var sum = 0; foreach (var x in new A().M()) sum += x; return sum; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "func (a *A) M() iter.Seq[int32] {"
    And the package contains "for x := range NewA().M() {"
