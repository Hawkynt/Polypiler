using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The variables that are written and never read (#3872), which g++ warns of.</summary>
[TestFixture]
public sealed class CppUnreadTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);

  private static string Emitted(string members)
    => CppEmitter.Emit(Legalize(ImportCSharp("using System; " + members), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase("public static class C { public static int F(int[] a, int i) { var x = a[i++]; return i; } }", "[[maybe_unused]] std::int32_t x =", TestName = "declared only")]
  [TestCase("public static class C { public static int F(int[] a, int i) { var x = 0; if (i > 1) x = a[i++]; return i; } }", "[[maybe_unused]] std::int32_t x =", TestName = "assigned only")]
  [TestCase("public static class C { public static int F(int[] a, int i) { var x = a[i++]; x &= 31; return i; } }", "[[maybe_unused]] std::int32_t x =", TestName = "an operation on itself")]
  [TestCase("public static class C { public static int F(int[] a, int n) { var x = a[n++] > 1; return n; } }", "[[maybe_unused]] bool x =", TestName = "a truth value")]
  [TestCase("public static class C { public static int F(int n) { Span<byte> x = stackalloc byte[4]; return n; } }", "[[maybe_unused]] std::span<", TestName = "a view of the stack")]
  [TestCase("public sealed class C { private int _n; public C(int[] a, int i) { var x = a[i++]; this._n = i; } public int N() => this._n; }", "[[maybe_unused]] std::int32_t x =", TestName = "in a constructor")]
  [TestCase("public sealed class C { private int _n; public int N(int[] a, int i) { var x = a[i++]; this._n = i; return this._n; } }", "[[maybe_unused]] std::int32_t x =", TestName = "in a method")]
  [TestCase("public static class C { public static Func<int, int> F(int[] a) => i => { var x = a[i++]; return i; }; }", "[[maybe_unused]] std::int32_t x =", TestName = "in a closure")]
  public void AVariableThatIsNeverRead_IsMarked(string source, string declaration) => Assert.That(Emitted(source), Does.Contain(declaration));

  [TestCase("public static class C { public static int F(int n) { var x = n * 2; x += 1; return x; } }", TestName = "read")]
  [TestCase("public static class C { public static Func<int> F(int n) { var x = n * 2; return () => x; } }", TestName = "read in a closure")]
  [TestCase("public static class C { public static int F(int n) { var x = n; var y = 1; y = x; x = y; return n; } }", TestName = "read for another")]
  [TestCase("public static class C { public static int F(int n) { string x = n > 1 ? \"a\" : \"b\"; return n; } }", TestName = "a string, which has a destructor")]
  [TestCase("public static class C { public static int F(int n) { var x = new byte[n]; return n; } }", TestName = "an array, which has a destructor")]
  public void AVariableThatIsReadOrHasADestructor_IsNot(string source) => Assert.That(Emitted(source), Does.Not.Contain("maybe_unused"));

  [Test]
  public void AVariableInTheBlockOfAValue_IsFound() {
    var (inner, step) = (L("x", IrType.I32), L("k", IrType.I32));
    var block = new IrBlockValue(Block(new IrDeclare(inner, I(2)), new IrDeclare(step, I(0)), new IrExprStmt(new IrStep(R(step), true, false, false))), I(3));
    Assert.That(CppUnread.Of(Block(new IrReturn(block)), _ => false), Is.EquivalentTo(new[] { inner, step }));
  }

  [Test]
  public void EveryNumberWithoutADestructor_IsFound() {
    var locals = new[] { L("a", IrType.U8), L("b", IrType.F64), L("c", IrType.Bool), L("d", IrType.Pointer(IrType.U8)), L("e", IrType.ReadOnlySpan(IrType.U8)) };
    Assert.That(CppUnread.Of(Block([.. locals.Select(local => new IrDeclare(local, null)), new IrDeclare(L("f", IrType.Memory(IrType.U8)), null), new IrDeclare(L("g", _bytes), null), new IrDeclare(L("h", IrType.String), null)]), _ => false), Is.EquivalentTo(locals));
  }

}
