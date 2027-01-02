using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The variables that are written and never read (#3872), which g++ warns of, and what nothing needs, which clang++ warns of (#4422).</summary>
[TestFixture]
public sealed class CppUnreadTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);

  private static string Emitted(string members)
    => CppEmitter.Emit(Legalize(ImportCSharp("using System; " + members), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase("public static class C { public static int F(int[] a, int i) { var x = a[i++]; return i; } }", "[[maybe_unused]] std::int32_t x =", TestName = "declared only")]
  [TestCase("public static class C { public static int F(int[] a, int i) { var x = 0; if (i > 1) x = a[i++]; return i; } }", "[[maybe_unused]] std::int32_t x =", TestName = "assigned only")]
  [TestCase("public static class C { public static int F(int[] a, int i) { var x = a[i++]; x &= 31; return i; } }", "[[maybe_unused]] std::int32_t x =", TestName = "an operation on itself")]
  [TestCase("public static class C { public static int F(int[] a, int n) { var x = a[n++] > 1; return n; } }", "[[maybe_unused]] bool x =", TestName = "a truth value")]
  [TestCase("public static class C { public static int F(int n) { Span<byte> x = stackalloc byte[4]; return n; } }", "[[maybe_unused]] std::array<std::uint8_t, 4> x{};", TestName = "an array of the stack")]
  [TestCase("public static class C { public static int F(int n) { Span<byte> x = stackalloc byte[n]; return n; } }", "[[maybe_unused]] std::span<", TestName = "a view of the stack")]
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
  public void TheMostWordAsADouble_KeepsItsValue() {
    var module = new IrModule("M", [Function("f", IrType.F64, [], new IrReturn(new IrConvert(IrType.F64, U(uint.MaxValue))))]);
    Assert.That(CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain("return 4294967295.0;"));
  }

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

  private static string OfClass(string members) => Emitted($"using System.Collections.Generic; public static class C {{ {members} }}");

  /// <summary>Test design of #4422, 1 and 3: nobody reaches them, public or not.</summary>
  [TestCase("private const int Seven = 7; public static int F(int n) => n * Seven;", TestName = "a number")]
  [TestCase("public const int Seven = 7; public static int F(int n) => n * Seven;", TestName = "a public number")]
  [TestCase("private const string Seven = \"7\"; public static int F(int n) => n;", TestName = "a text")]
  [TestCase("private static readonly int[] Seven = { 7, 8 }; public static int F(int n) => n;", TestName = "a table")]
  [TestCase("private const int Seven = 7; private static int _n = Seven; public static int F(int n) => _n += n;", TestName = "the number of the first value of a global")]
  public void AConstantTheCppDoesNotName_IsNotDeclared(string members) => Assert.That(OfClass(members), Does.Not.Contain("ply_c_"));

  [Test]
  public void AModuleWithoutADeclaredConstant_HasNoEmptyNamespace()
    => Assert.That(OfClass("private const int Seven = 7; public static int F(int n) => n * Seven;"), Does.Not.Contain("namespace {"));

  /// <summary>Test design of #4422, 2: a function, a closure, a class and the first value of a global read a constant.</summary>
  [Test]
  public void AConstantTheCppNames_IsDeclaredInFrontOfItsReader() {
    var (n, step, first) = (L("n", IrType.I32), new IrModuleConst("STEP", IrType.I32, [3]), new IrModuleConst("FIRST", IrType.I32, [4]) { IsPublic = true });
    var (steps, unread) = (new IrModuleConst("STEPS", IrType.Array(IrType.I32), [5, 6]), new IrModuleConst("UNREAD", IrType.Array(IrType.I32), [7]));
    var count = new IrGlobal("count", IrType.I32, new IrConstRef(first));
    var module = new IrModule("M", [Function("f", IrType.I32, [n], new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(n), new IrConstRef(step)), Bin(IrBinaryOp.Add, new IrArrayLoad(new IrConstRef(steps), I(1)), new IrGlobalRef(count)))))]) {
      Constants = [unread, step, first, steps], Globals = [count]
    };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var source = CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.That(source, Does.Contain("""
      const std::int32_t ply_c_step = 3;
      const std::int32_t ply_c_first = 4;
      constexpr std::array<std::int32_t, 2> ply_c_steps = {5, 6};
      std::int32_t ply_g_count = ply_c_first;
      """.ReplaceLineEndings("\n")).And.Not.Contain("ply_c_unread"));
    CompileAndRun(module, CppProfile.Cpp20, "#include \"m.hpp\"\nint main() { return m::f(2) == 16 ? 0 : 1; }\n");
  }

  [Test]
  public void AConstantAClosureOrAMethodReads_IsDeclared() => Assert.Multiple(() => {
    Assert.That(OfClass("private static readonly int[] Steps = { 5, 6 }; public static Func<int, int> F() => i => Steps[i];"), Does.Contain("ply_c_steps = {5, 6};"));
    Assert.That(Emitted("public sealed class C { private static readonly int[] Steps = { 5, 6 }; private int _n; public int N(int i) => this._n += Steps[i]; }"), Does.Contain("{5, 6};"));
  });

  /// <summary>Test design of #4422, 5 and 6.</summary>
  [Test]
  public void AVariableAssignedToItself_IsNotWritten() {
    var (n, m, other, count) = (L("n", IrType.I32), L("m", IrType.I32), new IrGlobal("other", IrType.I32, null), new IrGlobal("count", IrType.I32, null));
    var shared = new IrGlobal("shared", IrType.I32, null) { IsVolatile = true };
    var module = new IrModule("M", [Function("f", IrType.I32, [n, m],
      new IrAssign(n, new IrConditional(B(true), R(n), I(0))),
      new IrAssign(m, R(m)),
      new IrGlobalAssign(count, new IrGlobalRef(count)),
      new IrGlobalAssign(shared, new IrGlobalRef(shared)),
      new IrGlobalAssign(count, new IrGlobalRef(other)),
      new IrGlobalAssign(count, R(n)),
      new IrAssign(n, R(m)),
      new IrAssign(n, new IrGlobalRef(count)),
      new IrReturn(R(n)))]) { Globals = [count, other, shared] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var decided = CppDecidedConditions.Decide(module).Functions[0].Body.Statements;
    Assert.That(decided, Is.EqualTo(module.Functions[0].Body.Statements.Skip(3)));
  }

  [TestCase("byte[] a", "a.Length", "static_cast<void>(a.size());", TestName = "the length of an array")]
  [TestCase("string a", "a.Length", "static_cast<void>(a.size());", TestName = "the length of a text")]
  [TestCase("List<int> a", "a.Count", "static_cast<void>(a.size());", TestName = "the count of a list")]
  public void AnUnreadLength_IsMarked(string parameter, string length, string written)
    => Assert.That(OfClass($"public static int F({parameter}) {{ var made = new List<int>({length}); made.Add(1); return made[0]; }}"), Does.Contain("  " + written + "\n"));

  /// <summary>Test design of #4422, 7 and 8: what traps still does, and a compiler takes an operator nobody reads.</summary>
  [Test]
  public void AnUnreadOperatorOnACall_IsMarked_AndANullArrayStillThrows() {
    var (n, count, items) = (L("n", IrType.I32), new IrGlobal("count", IrType.I32, null), L("items", IrType.Array(IrType.I32)));
    var module = new IrModule("M", [
      Function("step", false, IrType.I32, [n], new IrGlobalAssign(count, Bin(IrBinaryOp.Add, new IrGlobalRef(count), R(n))), new IrReturn(new IrGlobalRef(count))),
      Function("f", IrType.I32, [n],
        new IrExprStmt(Bin(IrBinaryOp.Add, new IrCall("step", IrType.I32, [R(n)]), I(1))),
        new IrExprStmt(new IrUnary(IrUnaryOp.Negate, new IrCall("step", IrType.I32, [R(n)]))),
        new IrReturn(new IrGlobalRef(count))),
      Function("g", IrType.Void, [n],
        new IrDeclare(items, new IrNull(items.Type)),
        new IrIf(Bin(IrBinaryOp.Greater, R(n), I(0)), Block(new IrAssign(items, new IrNewArray(items.Type, R(n)))), null),
        new IrExprStmt(new IrArrayLength(R(items))))
    ]) { Globals = [count] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    CompileAndRun(module, CppProfile.Cpp20, """
      #include "m.hpp"
      #include <exception>
      int main() {
        if (m::f(3) != 6)
          return 1;
        m::g(2);
        try {
          m::g(0);
        } catch (const std::exception&) {
          return 0;
        }
        return 2;
      }
      """);
  }

  /// <summary>Where the assignment is gone every call gives the parameter one value, which the function then holds itself.</summary>
  [TestCase(5L, "F64", "return 5.0;")]
  [TestCase(-2147483648L, "F64", "return -2147483648.0;")]
  [TestCase(4294967295L, "F64", "static_cast<double>(4294967295LL)")]
  [TestCase(5L, "F32", "static_cast<float>(")]
  public void AConstantIntegerAsADouble_IsItsLiteral(long value, string type, string written) {
    var (to, from) = (type == "F64" ? IrType.F64 : IrType.F32, value > int.MaxValue ? IrType.I64 : IrType.I32);
    var module = new IrModule("M", [Function("f", to, [], new IrReturn(new IrConvert(to, C(from, value))))]);
    Assert.That(CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(written));
  }

}
