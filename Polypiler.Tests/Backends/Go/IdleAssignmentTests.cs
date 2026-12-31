using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>A variable that gets its own value (#4483): Go leaves the assignment out, which <c>go vet</c> reports.</summary>
[TestFixture]
public sealed class IdleAssignmentTests {

  private static string Emit(string members)
    => string.Concat(GoEmitter.Emit(PrototypeFixture.Import("S.cs", $"using System; public static class S {{ {members} }}"), GoProfile.Default).Select(file => file.Content)).ReplaceLineEndings("\n");

  // Rows 1 and 3.
  [TestCase("public static int F(int n) { int r = n % 5; r = r switch { 3 when n < 4 => 6, 4 when n < 5 => 7, _ => r }; return r; }", "r = r", TestName = "Go idle assignment: the last arm of a switch")]
  [TestCase("public static int F(int n) { for (var i = 0; i < 3; ++i) { n = i switch { 1 => n + 2, _ => n }; n += i; } return n; }", "\tn = n\n", TestName = "Go idle assignment: in a loop")]
  [TestCase("private static int _g; public static int F(int n) { _g = n switch { > 2 => n, _ => _g }; return _g; }", "g = g", TestName = "Go idle assignment: a variable of the module")]
  [TestCase("public static int F(int n) { Func<int, int> f = x => { x = x switch { 1 => 4, _ => x }; return x + n; }; return f(3) + f(n); }", "x = x", TestName = "Go idle assignment: in a closure")]
  public void AVariableThatGetsItself_IsNotAssigned(string members, string absent) => Assert.That(Emit(members), Does.Not.Contain(absent));

  // Row 2.
  [TestCase("public static int F(int n, int k) { k = n switch { > 2 => k, _ => 5 }; return k; }", "\tif n <= 2 {\n\t\tk = 5\n\t}\n", TestName = "Go idle assignment: the first branch alone")]
  [TestCase("public static int F(int n, int k) { k = n switch { > 2 => 5, _ => k }; return k; }", "\tif n > 2 {\n\t\tk = 5\n\t}\n", TestName = "Go idle assignment: the second branch alone")]
  [TestCase("private static int _c; private static bool T() { ++_c; return _c > 3; } public static int F(int n) { n = (T() ? 1 : 0) switch { 1 => n, _ => n }; return n + _c; }", "t() ", TestName = "Go idle assignment: both branches, the condition stays")]
  [TestCase("public static int F(int n) { var k = n + 1; k = n switch { 3 => k, _ => k }; return n; }", "_ = k", TestName = "Go idle assignment: a variable nothing else reads")]
  public void WhatIsLeft_IsWrittenPlainly(string members, string expected) => Assert.That(Emit(members), Does.Contain(expected));

  [TestCase("k = n switch { 3 => k, _ => k };", TestName = "Go idle assignment: declared with a value")]
  [TestCase("if (n > 1) k = n switch { 3 => 5, _ => k };", TestName = "Go idle assignment: declared with a value, one arm written")]
  public void AVariableOnlySuchAssignmentsRead_IsUsedStill(string statement) => Assert.That(Emit($"public static int F(int n) {{ var k = n + 1; {statement} return n; }}"), Does.Contain("_ = k").And.Not.Contain("k = k"));

  // Two variables of one name: which of them the other uses are of is not asked.
  [Test]
  public void AVariableWhoseNameIsDeclaredTwice_KeepsAUse() {
    var written = Emit("public static int F(int n) { var s = 0; if (n > 3) { var k = n + 1; k = n switch { 5 => 1, 6 => 2, _ => k }; s = 4; } if (n > 4) { var k = n + 2; s += k * k; } return s; }");
    Assert.That(written, Does.Not.Contain("k = k"));
    Assert.That(written, Does.Contain("_ = k").Or.Not.Contain("k := n + 1"));
  }

  // Row 4.
  [TestCase("public static int F(int n, int k) { if (n > 2) k = n; return k; }", "k = n", TestName = "Go idle assignment: another variable")]
  [TestCase("private static int _g, _h; public static int F(int n) { _h = n; _g = _h; return _g; }", "g = h", TestName = "Go idle assignment: another variable of the module")]
  [TestCase("public static int F(int n) { n = (byte)n; return n; }", "n = int32(uint8(n))", TestName = "Go idle assignment: a converted value")]
  [TestCase("public sealed class A { public int X; } public static int F(A a) { a.X = a.X; return 1; }", "a.X", TestName = "Go idle assignment: a field, which may panic")]
  public void AnotherValue_IsAssigned(string members, string expected) => Assert.That(Emit(members), Does.Contain(expected));

}
