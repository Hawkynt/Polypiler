using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// #4574: a span in a variable is its array with a start and a length. Test design 1 to 4: every call of
/// <c>SpanParameters.cs</c> has the outcome of the C# build after the rewriting, its traps among them; the
/// texts hold a whole span as its array alone, the public function of one that takes parts, and no test of an
/// index that lies in the span; what has no array and bounds to name is refused.
/// </summary>
[TestFixture]
public sealed class PowerBasicSpansTests {

  private static readonly Lazy<IrModule> _rewritten = new(() => Rewritten(SpanParameterCalls.Imported()));

  private static IrModule Rewritten(IrModule module) => PowerBasicSpans.Prove(PowerBasicSpans.Run(module));

  private static string Text(string members) {
    var translated = PowerBasicFixtures.Translate(Imported(members));
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    return translated.Files!.Single().Content.Replace("\r\n", "\n");
  }

  private static IReadOnlyList<string> Problems(string members) => PowerBasicFixtures.Translate(Imported(members)).Problems;

  private static IrModule Imported(string members) => PrototypeFixture.Import("Snippet.cs", $"using System; using System.Runtime.InteropServices; public static class Snippet {{ {members} }}");

  private static IEnumerable<TestCaseData> Calls() => SpanParameterCalls.All().Select(call => new TestCaseData(call).SetArgDisplayNames(call.ToString()));

  [TestCaseSource(nameof(Calls))]
  public void RewrittenModule_DoesWhatTheCSharpBuildDoes(object call)
    => Assert.That(Interpreted(_rewritten.Value, (PrototypeCall)call), Is.EqualTo(SpanParameterCalls.DotNet((PrototypeCall)call)));

  /// <summary>What the interpreter does for a call; the exception a cut throws is the trap the source's cut is.</summary>
  private static string Interpreted(IrModule module, PrototypeCall call) {
    try {
      return PrototypeFixture.InterpretedOutcome(module, call);
    } catch (IrException exception) when (exception.Class == IrExceptionClass.ArgumentOutOfRangeException) {
      return PrototypeFixture.Trap(IrTrap.ArgumentOutOfRange);
    }
  }

  [Test]
  public void RewrittenModule_IsWellTyped_AndHasNoSpanVariable() {
    Assert.That(IrVerifier.Verify(_rewritten.Value), Is.Empty);
    Assert.That(_rewritten.Value.Functions.SelectMany(function => function.Parameters.Concat(function.Locals)).Where(local => local.Type.IsView), Is.Empty);
  }

  [Test]
  public void WholeSpans_AreTheArrayAlone() {
    var text = Text("public static int Sum(ReadOnlySpan<byte> data) { var sum = 0; foreach (var b in data) sum += b; return sum; } public static int Both(byte[] a) => Sum(a) + Sum(a.AsSpan());");
    Assert.That(text, Does.Contain("FUNCTION Sum&(data_() AS BYTE)").And.Contain("Sum&(a())").And.Not.Contain("Part").And.Not.Contain("SpanIndex"));
  }

  [Test]
  public void PartOfAnArray_TakesThreeValues_AndThePublicFunctionTheArray() {
    var text = Text("public static int Sum(ReadOnlySpan<byte> data) { var sum = 0; foreach (var b in data) sum += b; return sum; } public static int Rest(byte[] a) => Sum(a.AsSpan(1));");
    Assert.That(text, Does.Contain("FUNCTION SumPart&(data_() AS BYTE, BYVAL dataStart AS LONG, BYVAL dataLength AS LONG)")
      .And.Contain("Sum& = SumPart&(data_(), 0, UBOUND(data_) + 1)").And.Contain("SumPart&(a(), SpanSlice&(").And.Not.Contain("SpanIndex"));
  }

  /// <summary>An index a comparison on the way bounds needs no test; any other is tested.</summary>
  [TestCase("for (var i = 0; i < d.Length; ++i) n += d[i];", false)]
  [TestCase("for (var i = 0; i < d.Length; i += 2) n += d[i];", true, Description = "a step of two may wrap round to a negative index")]
  [TestCase("var i = 0; while (i < d.Length && d[i] > 0) { ++i; }", false)]
  [TestCase("var i = 0; while (d.Length > i && d[i] > 0) { ++i; }", false)]
  [TestCase("var i = 0; while (i < d.Length) { if (d[i] == 0) { ++i; continue; } n += d[i]; ++i; }", true, Description = "a step in front of a continue ends what the condition says")]
  [TestCase("if (k >= 0 && k < d.Length) n = d[k];", false)]
  [TestCase("if (k < d.Length) n = d[k];", true)]
  [TestCase("if (k >= 0) n = d[k];", true)]
  [TestCase("if (k >= 0 && k <= d.Length) n = d[k];", true)]
  [TestCase("for (var i = 0; i < d.Length; ++i) n += d[i + 1];", true)]
  [TestCase("var i = 0; do { n += d[i]; ++i; } while (i < 3);", true)]
  [TestCase("n = d[k * k];", true)]
  [TestCase("n = d[Math.Abs(k)];", true)]
  public void Index_IsTested_UnlessItLiesInTheSpan(string body, bool tested) {
    var module = Rewritten(PrototypeFixture.Import("Snippet.cs", "using System; public static class Snippet { private static int F(ReadOnlySpan<byte> d, int k) { var n = 0; " + body + " return n; } public static int G(byte[] a, int k) => F(a.AsSpan(1), k); }"));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions.Any(function => function.Name == "SpanIndex"), Is.EqualTo(tested));
  }

  /// <summary>An index that is no <c>int</c> is tested in its own type; a name a function of the module has is not taken.</summary>
  [Test]
  public void IndexOfAnotherType_AndTakenNames() {
    var bytes = IrType.ReadOnlySpan(IrType.U8);
    var (d, i, u) = (new IrLocal("d", bytes), new IrLocal("i", IrType.I32), new IrLocal("u", IrType.U32));
    var (from, start) = (new IrLocal("dstart", IrType.I32), new IrLocal("a", IrType.Array(IrType.U8)));
    var part = new IrFunction("F", false, IrType.U8, [d, i, u], [from], new IrBlock([
      new IrDeclare(from, new IrConst(IrType.I32, 1)),
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(i), new IrLocalRef(from)), new IrBlock([new IrReturn(new IrArrayLoad(new IrLocalRef(d), new IrLocalRef(i)))]), null),
      new IrReturn(new IrArrayLoad(new IrLocalRef(d), new IrLocalRef(u)))]));
    var view = new IrIntrinsic(IrIntrinsicOp.ViewOf, bytes, [new IrLocalRef(start), new IrConst(IrType.I32, 1)]);
    var caller = new IrFunction("G", true, IrType.U8, [start, i, u], [], new IrBlock([new IrReturn(new IrCall("F", IrType.U8, [view, new IrLocalRef(i), new IrLocalRef(u)]))]));
    var taken = new IrFunction("SpanIndex", true, IrType.Void, [], [], new IrBlock([]));
    var module = Rewritten(new IrModule("M", [part, caller, taken]));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions.Select(function => function.Name), Is.SupersetOf(new[] { "SpanIndex", "SpanIndex2", "SpanIndexU32", "SpanSlice" }));
    Assert.That(module.Functions[0].Parameters.Concat(module.Functions[0].Locals).Select(local => local.Name.ToUpperInvariant()), Is.Unique);
    string Run(int index, uint unsigned) => PrototypeFixture.InterpretedOutcome(module, new("G", [new byte[] { 10, 20, 30 }, index, unsigned]));
    Assert.That(Run(1, 0), Does.StartWith("30"));
    Assert.That(Run(0, 0), Does.StartWith("20"));
    Assert.That(Run(0, 2), Is.EqualTo(PrototypeFixture.Trap(IrTrap.IndexOutOfRange)));
    Assert.That(Run(0, uint.MaxValue), Is.EqualTo(PrototypeFixture.Trap(IrTrap.IndexOutOfRange)));
  }

  /// <summary>A table is passed to no function, so the call gets a copy of it; a view of a lambda's own is rewritten in the lambda.</summary>
  [TestCase("static int N(ReadOnlySpan<int> d) => d[1] + d.Length; static ReadOnlySpan<int> T => new[] { 1, 2, 3 }; public static int F() => N(T);", 5)]
  [TestCase("static int N(ReadOnlySpan<int> d) => d[1] + d.Length; public static int F() { Func<int, int> f = x => { ReadOnlySpan<int> s = new[] { x, 2, 3 }; var t = s[1..]; return N(t) * 10 + t[0]; }; return f(1); }", 52)]
  [TestCase("static int N(ReadOnlySpan<int> d) => d.Length; public static int F() { var a = new[] { 1, 2, 3 }; return a.AsSpan(1).Slice(1).Length * 10 + N(a.AsSpan(a[0])) + a.AsSpan(1)[a[0]]; }", 15)]
  [TestCase("public static int F() { var a = new[] { 1, 2, 3 }; a.AsSpan(1)[1]++; a.AsSpan(a[0])[0] = 7; return a[1] * 10 + a[2]; }", 74)]
  public void OtherPlacesOfViews_DoWhatTheSourceDoes(string members, int expected) {
    var module = PrototypeFixture.Import("Snippet.cs", "using System; public static class Snippet { " + members + " }");
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [])), Is.EqualTo(expected.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    var rewritten = Rewritten(module);
    Assert.That(IrVerifier.Verify(rewritten), Is.Empty);
    Assert.That(PrototypeFixture.InterpretedOutcome(rewritten, new("F", [])), Is.EqualTo(expected.ToString(System.Globalization.CultureInfo.InvariantCulture)));
  }

  /// <summary>Span variables that name another one, change their array, trade places or get a value late, and arrays of fields, interfaces and <c>stackalloc</c>.</summary>
  [TestCase("static int N(ReadOnlySpan<int> d) { var e = d; var n = 0; for (var i = 0; i < e.Length; ++i) n += e[i]; return n; } public static int F() { var a = new[] { 1, 2, 3 }; return N(a.AsSpan(1)); }", 5)]
  [TestCase("static int N(ReadOnlySpan<int> d, int[] o) { d = d.Slice(1); d = o.AsSpan(d.Length); return d[0] * 10 + d.Length; } public static int F() => N(new[] { 1, 2, 3 }, new[] { 4, 5, 6, 7 });", 62)]
  [TestCase("public static int F() { var a = new[] { 1, 2, 3 }; var b = new[] { 4, 5, 6, 7 }; Span<int> x = a.AsSpan(1); Span<int> y = b; for (var i = 0; i < 3; ++i) { var t = x; x = y; y = t; } y[0] = 9; return x[0] * 1000 + x.Length * 100 + b[0] * 10 + y.Length; }", 4442)]
  [TestCase("static int P(int k) { var a = new[] { 1, 2, 3 }; var b = new[] { 4, 5 }; ReadOnlySpan<int> s; if (k > 0) s = a; else s = b.AsSpan(1); return s[0] * 10 + s.Length; } public static int F() => P(1) * 100 + P(0);", 1351)]
  [TestCase("public static int F() { var a = new[] { 1, 2, 3 }; Span<int> s = a; s[0] = 5; s = new int[2]; s[0] = 6; return a[0] * 10 + s.Length; }", 52)]
  [TestCase("static int P(int k) { Span<int> s = k > 0 ? stackalloc int[2] : stackalloc int[3]; s[1] = k; return s.Length * 10 + s[1]; } public static int F() => P(1) * 100 + P(0);", 2130)]
  [TestCase("static int N(Span<int> d) { d[0] = 4; return d.Length; } public static int F() { Span<int> t = stackalloc int[3]; var n = N(t[1..]); return t[1] * 10 + n; }", 42)]
  [TestCase("sealed class Box { private readonly int[] _b = { 1, 2, 3, 4 }; private int _n; private int Next() => ++this._n; static int S(ReadOnlySpan<int> d) => d[0]; public int Run() => S(this._b.AsSpan(1)) * 100 + S(this._b.AsSpan(this.Next() + 1)) * 10 + S(this._b.AsSpan(1).Slice(this.Next())); } public static int F() => new Box().Run();", 234)]
  [TestCase("interface ISum { int Of(ReadOnlySpan<int> d); } sealed class One : ISum { public int Of(ReadOnlySpan<int> d) => d[0]; } sealed class Two : ISum { public int Of(ReadOnlySpan<int> d) => d[0] * 2; } static int Use(ISum s, int[] a) => s.Of(a.AsSpan(1)); public static int F() => Use(new One(), new[] { 1, 3 }) * 10 + Use(new Two(), new[] { 1, 3 });", 36)]
  public void SpanVariables_DoWhatTheSourceDoes(string members, int expected) => this.OtherPlacesOfViews_DoWhatTheSourceDoes(members, expected);

  private static readonly IrType _ints = IrType.Span(IrType.I32);

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrExpr View(IrExpr array, params IrExpr[] bounds) => new IrIntrinsic(IrIntrinsicOp.ViewOf, _ints, [array, .. bounds]);

  /// <summary>Forms of the IR the C# frontend does not write: steps of elements, block values, <c>for</c> loops and bindings. A part of 1, 2, 3, 4 from 1 on; the same outcome before and after.</summary>
  [TestCase("step", "3 | [1,3,3,4]")]
  [TestCase("step as a value", "2 | [1,3,3,4]")]
  [TestCase("block value", "4 | [1,2,3,4]")]
  [TestCase("block value passed on", "3 | [1,2,3,4]")]
  [TestCase("for", "9 | [1,2,3,4]")]
  [TestCase("for with a step in the index", "9 | [1,2,3,4]")]
  [TestCase("bound index", "3 | [1,2,3,4]")]
  [TestCase("store of a step", "2 | [1,2,5,4]")]
  public void OtherFormsOfTheIr_KeepTheirMeaning(string form, string expected) {
    var (d, a, i, n) = (new IrLocal("d", _ints), new IrLocal("a", IrType.Array(IrType.I32)), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32));
    IrExpr At(IrExpr index) => new IrArrayLoad(new IrLocalRef(d), index);
    IrExpr Step(IrExpr target) => new IrStep(target, true, true, false);
    var length = new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(d)]);
    IrStmt Adds(IrExpr value) => new IrAssign(n, new IrBinary(IrBinaryOp.Add, new IrLocalRef(n), value));
    var held = new IrLocal("held", IrType.I32);
    IrExpr Cut() => new IrBlockValue(new IrBlock([new IrDeclare(held, I32(1))]), new IrIntrinsic(IrIntrinsicOp.Slice, _ints, [new IrLocalRef(d), new IrLocalRef(held)]));
    IrStmt[] body = form switch {
      "step" => [new IrExprStmt(Step(At(I32(0)))), new IrAssign(n, At(I32(0)))],
      "step as a value" => [new IrAssign(n, Step(At(I32(0))))],
      "block value" => [new IrAssign(n, new IrArrayLoad(Cut(), I32(1)))],
      "block value passed on" => [new IrAssign(n, new IrCall("First", IrType.I32, [Cut()]))],
      "for" => [new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), length), new IrBlock([Adds(At(new IrLocalRef(i)))]), new IrBlock([new IrExprStmt(Step(new IrLocalRef(i)))]))],
      "for with a step in the index" => [new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), length), new IrBlock([Adds(At(Step(new IrLocalRef(i))))]), new IrBlock([]))],
      "bound index" => [new IrAssign(n, At(new IrBind(i, I32(1))))],
      _ => [new IrStore(new IrLocalRef(d), I32(1), new IrBinary(IrBinaryOp.Add, At(I32(1)), new IrBinary(IrBinaryOp.Add, Step(new IrLocalRef(n)), I32(2)))), Adds(I32(1))]
    };
    var function = new IrFunction("N", false, IrType.I32, [d], [i, n, held], new IrBlock([new IrDeclare(i, I32(0)), new IrDeclare(n, I32(0)), .. body, new IrReturn(new IrLocalRef(n))]));
    var first = new IrFunction("First", false, IrType.I32, [d], [], new IrBlock([new IrReturn(At(I32(0)))]));
    var caller = new IrFunction("F", true, IrType.I32, [a], [], new IrBlock([new IrReturn(new IrCall("N", IrType.I32, [View(new IrLocalRef(a), I32(1))]))]));
    var module = new IrModule("M", [function, first, caller]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var rewritten = Rewritten(module);
    Assert.That(IrVerifier.Verify(rewritten), Is.Empty);
    var call = new PrototypeCall("F", [new[] { 1, 2, 3, 4 }]);
    Assert.That(Interpreted(module, call), Is.EqualTo(expected));
    Assert.That(Interpreted(rewritten, call), Is.EqualTo(expected));
  }

  /// <summary>A module without a span variable is the one given.</summary>
  [Test]
  public void ModuleWithoutSpans_Stays() {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap("public static int F(int[] a) => a[0];"));
    Assert.That(Rewritten(module), Is.SameAs(module));
  }

  [TestCase("public static uint F(ReadOnlySpan<byte> d) => MemoryMarshal.Cast<byte, uint>(d)[0];", TestName = "a reinterpreted span")]
  [TestCase("public static uint F(ReadOnlySpan<byte> d) { var w = MemoryMarshal.Cast<byte, uint>(d); return w[0]; }", TestName = "a reinterpreted span in a variable")]
  [TestCase("static int N(ReadOnlySpan<uint> d) => d.Length; public static int F(ReadOnlySpan<byte> d) => N(MemoryMarshal.Cast<byte, uint>(d));", TestName = "a reinterpreted span passed on")]
  [TestCase("public static ReadOnlySpan<byte> F(ReadOnlySpan<byte> d) => d.Slice(1);", TestName = "a span as a result")]
  public void ViewWithoutAnArray_IsRefusedByName(string members)
    => Assert.That(Problems(members), Is.Not.Empty.And.All.Contains("PLY125"));

  /// <summary>A function whose signature has to stay keeps its spans: one a lambda captures them of, one that leaves them out, one a global's value calls.</summary>
  [TestCase("captured")]
  [TestCase("default")]
  [TestCase("initializer")]
  [TestCase("async")]
  [TestCase("value")]
  public void FunctionWhoseSpanHasToStay_KeepsIt(string why) {
    var bytes = IrType.ReadOnlySpan(IrType.U8);
    var d = new IrLocal("d", bytes);
    IrExpr length = new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(d)]);
    var function = new IrFunction("F", false, IrType.I32, [d], [], new IrBlock([new IrReturn(length)]));
    var empty = new IrIntrinsic(IrIntrinsicOp.ViewOf, bytes, [new IrNewArray(IrType.Array(IrType.U8), new IrConst(IrType.I32, 0))]);
    var module = new IrModule("M", [why switch {
      "captured" => function with { Body = new IrBlock([new IrReturn(new IrInvoke(IrType.I32, IrLambda.Of([], IrType.I32, [], new IrBlock([new IrReturn(length)])), []))]) },
      "default" => function with { Defaults = [empty] },
      "async" => function with { ReturnType = IrType.Async(IrType.I32) },
      _ => function
    }]);
    if (why == "value")
      module = module with { Functions = [function, new IrFunction("G", true, IrType.Void, [], [], new IrBlock([new IrExprStmt(new IrFunctionRef(IrType.Function(new IrFunctionType([bytes], IrType.I32)), "F"))]))] };
    if (why == "initializer")
      module = module with { Globals = [new IrGlobal("G", IrType.I32, new IrCall("F", IrType.I32, [empty]))] };
    Assert.That(PowerBasicSpans.Run(module).Module.Functions[0].Parameters[0].Type, Is.EqualTo(bytes));
  }

  [Test]
  public void MissingArguments_Throw() {
    Assert.That(() => PowerBasicSpans.Run(null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicSpans.Prove(null!), Throws.ArgumentNullException);
  }

}
