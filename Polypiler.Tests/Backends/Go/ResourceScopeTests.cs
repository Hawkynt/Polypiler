using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Resource scopes in Go (#3653): what defers, the function or a literal, and when the call of a <c>finally</c>
/// block is deferred itself. <c>be-go-resource-scopes.feature</c> compares what the packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class ResourceScopeTests {

  private const string Types = "public class R : IDisposable { public int N; public R(int n) { this.N = n; } public int Next() => this.N++; public void Dispose() { this.N = 0; } public void Skip(int n) { this.N += n; } } "
    + "public class V : IDisposable { public int N; public virtual void Dispose() { this.N = 1; } } public sealed class W : V { public override void Dispose() { this.N = 2; } } "
    + "public sealed class Q : IDisposable { public int N; void IDisposable.Dispose() { this.N = 3; } } "
    + "public class P : IDisposable { public int N; public void Dispose() { this.N = 4; } } public sealed class O : P { } ";

  private static IrModule Module(string members)
    => PrototypeFixture.Import("S.cs", $"using System; {Types}public static class S {{ static R _held; static R Make(int k) => k > 0 ? new R(k) : null; static void Swap(ref R r) {{ r = null; }} {members} }}");

  /// <summary>The Go of the body of a C# method of a number.</summary>
  private static string Body(string body, string parameters = "int k")
    => Emit(Module($"public static int F({parameters}) {{ {body} }}")).Split("func F(")[1].Split("\n}\n")[0].Split("{\n", 2)[1];

  // Rows 1, 2 and 5: nothing of the function follows, so the function defers.
  [TestCase("using var r = new R(k); return r.Next();", "\tr := NewR(k)\n\tdefer r.Dispose()\n\treturn r.Next()", TestName = "Go using: a declaration")]
  [TestCase("using var r = new R(k); using var q = new R(2); return r.Next() + q.Next();", "\tr := NewR(k)\n\tdefer r.Dispose()\n\tq := NewR(2)\n\tdefer q.Dispose()\n\treturn r.Next() + q.Next()", TestName = "Go using: two declarations")]
  [TestCase("using (R r = new R(k), q = new R(2)) return r.Next() + q.Next();", "\tr := NewR(k)\n\tdefer r.Dispose()\n\tq := NewR(2)\n\tdefer q.Dispose()\n\treturn r.Next() + q.Next()", TestName = "Go using: several declarators")]
  [TestCase("if (k > 1) { using var r = new R(k); return r.Next(); } else { using var q = new R(2); return q.Next(); }", "\tif k > 1 {\n\t\tr := NewR(k)\n\t\tdefer r.Dispose()\n\t\treturn r.Next()\n\t} else {\n\t\tq := NewR(2)\n\t\tdefer q.Dispose()\n\t\treturn q.Next()\n\t}", TestName = "Go using: both branches at the end")]
  // Something follows, or a loop is around it: a literal defers, and the resource is acquired in it.
  [TestCase("using (var r = new R(k)) { k = r.Next(); } return k;", "\tfunc() {\n\t\tr := NewR(k)\n\t\tdefer r.Dispose()\n\t\tk = r.Next()\n\t}()\n\treturn k", TestName = "Go using: a statement follows")]
  [TestCase("using (var r = new R(k)) using (var q = new R(2)) { k = r.Next(); } return k;", "\tfunc() {\n\t\tr := NewR(k)\n\t\tdefer r.Dispose()\n\t\tq := NewR(2)\n\t\tdefer q.Dispose()\n\t\tk = r.Next()\n\t}()\n\treturn k", TestName = "Go using: two in one literal")]
  [TestCase("while (k > 3) { using var r = new R(k); if (k == 7) break; k -= r.Next(); } return k;", "\t\tvar broke bool\n\t\tfunc() {\n\t\t\tr := NewR(k)\n\t\t\tdefer r.Dispose()\n\t\t\tif k == 7 {\n\t\t\t\tbroke = true\n\t\t\t\treturn\n\t\t\t}\n", TestName = "Go using: in a loop")]
  [TestCase("try { using var r = new R(k); return r.Next(); } catch (Exception) { return 2; }", "\tvar result int32\n\tif err := plyTry(func() {\n\t\tr := NewR(k)\n\t\tdefer r.Dispose()\n\t\tresult = r.Next()\n\t}); err != nil {", TestName = "Go using: at the end of a try")]
  [TestCase("Func<int, int> f = x => { using var r = new R(x); return r.Next(); }; return f(k);", "\tf := func(x int32) int32 {\n\t\tr := NewR(x)\n\t\tif r != nil {\n\t\t\tdefer r.Dispose()\n\t\t}\n\t\treturn r.Next()\n\t}\n", TestName = "Go using: in a closure")]
  // Row 4: what the resource is.
  [TestCase("using var r = Make(k); return k;", "\tr := make_(k)\n\tif r != nil {\n\t\tdefer r.Dispose()\n\t}\n\treturn k", TestName = "Go using: a resource that may be null")]
  [TestCase("using (_held) { return k; }", "\tt0 := held\n\tif t0 != nil {\n\t\tdefer t0.Dispose()\n\t}\n\treturn k", TestName = "Go using: an expression")]
  [TestCase("using IDisposable r = new Q(); return k;", "\tvar r IDisposable = NewQ()\n\tdefer r.Dispose()\n\treturn k", TestName = "Go using: an interface")]
  [TestCase("using var r = new Q(); return r.N;", "\tr := NewQ()\n\tdefer r.Dispose()\n\treturn r.N", TestName = "Go using: an explicit implementation")]
  [TestCase("using var r = new V(); return r.N;", "\tr := NewV()\n\tdefer r.Dispose()\n\treturn r.N", TestName = "Go using: a virtual Dispose")]
  [TestCase("using var r = new O(); return r.N;", "\tr := NewO()\n\tdefer r.Dispose()\n\treturn r.N", TestName = "Go using: an inherited Dispose")]
  // Row 7: a finally block the source wrote.
  [TestCase("var r = new R(k); try { return r.Next(); } finally { r.Dispose(); }", "\tdefer r.Dispose()\n\treturn r.Next()", TestName = "Go finally: one call of a local")]
  [TestCase("var r = Make(k); try { return k; } finally { if (r != null) r.Dispose(); }", "\tif r != nil {\n\t\tdefer r.Dispose()\n\t}\n\treturn k", TestName = "Go finally: one call behind a test")]
  [TestCase("var r = Make(k); try { return k; } finally { r.Dispose(); }", "\tdefer func() {\n\t\tr.Dispose()\n\t}()\n\treturn k", TestName = "Go finally: a local that may be null, without a test")]
  [TestCase("var r = new R(k); try { r = new R(2); return k; } finally { r.Dispose(); }", "\tdefer func() {\n\t\tr.Dispose()\n\t}()\n", TestName = "Go finally: a local the try assigns")]
  [TestCase("var r = new R(k); try { k = 10 / k; } catch (Exception) { r = new R(2); } finally { r.Dispose(); } return k;", "\t\tdefer func() {\n\t\t\tr.Dispose()\n\t\t}()\n", TestName = "Go finally: a local a clause assigns")]
  [TestCase("var r = new R(k); try { Swap(ref r); return k; } finally { if (r != null) r.Dispose(); }", "\tdefer func() {\n", TestName = "Go finally: a local passed by reference")]
  [TestCase("var r = new R(k); Action f = () => { r = new R(3); }; try { f(); return k; } finally { r.Dispose(); }", "\tdefer func() {\n\t\tr.Dispose()\n\t}()\n", TestName = "Go finally: a local a closure assigns")]
  [TestCase("var r = new R(k); try { return k; } finally { r.Skip(k); }", "\tdefer func() {\n\t\tr.Skip(k)\n\t}()\n", TestName = "Go finally: a call with an argument")]
  [TestCase("var r = new R(k); try { return k; } finally { if (_held != null) r.Dispose(); }", "\tdefer func() {\n", TestName = "Go finally: a test of something else")]
  [TestCase("var r = Make(k); var q = new R(k); try { return k; } finally { if (r != null) q.Dispose(); }", "\tdefer func() {\n", TestName = "Go finally: a test of another local")]
  [TestCase("var r = Make(k); try { return k; } finally { if (r != null) r.Dispose(); else k = 2; }", "\tdefer func() {\n", TestName = "Go finally: a test with an else")]
  public void AScope_Defers(string body, string form) => Assert.That(Body(body), Does.Contain(form));

  /// <summary>The object of a variable of a class others derive from runs its own method, without a detour over the interface.</summary>
  [Test]
  public void AParameter_IsTested_AndItsOwnMethodCalled() {
    var text = Emit(Module("public static int F(V v) { using (v) return 1; }"));
    Assert.That(text, Does.Contain(" != nil {\n\t\tdefer ").And.Contain("func (v *V) Dispose() {"));
    Assert.That(text, Does.Not.Contain("AsIDisposable").And.Not.Contain(".(IDisposable)"));
  }

  /// <summary>The scope inside a block value and in a branch of an expression's statement is lowered too.</summary>
  [Test]
  public void AScopeInABlockValue_IsLowered() {
    var module = Module("public static int F(int k) { using var r = new R(k); return 1; }");
    var function = module.Functions.Single(function => function.Name == "F");
    var value = new IrBlockValue(new IrBlock([.. function.Body.Statements.OfType<IrUsing>().Select(scope => scope with { Body = Block() })]), I(3));
    var text = Emit(module with { Functions = [.. module.Functions.Select(each => each == function ? function with { Body = Block(new IrReturn(Bin(IrBinaryOp.Add, value, I(1)))) } : each)] });
    Assert.That(text, Does.Contain("\tfunc() {\n\t\tr := NewR(k)\n\t\tdefer r.Dispose()\n\t}()\n\treturn 3 + 1"));
  }

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void TheFixture_IsAccepted(string profile) {
    var translation = GoFixtures.Translate(ResourceFixtures.Imported(), GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
  }

}
