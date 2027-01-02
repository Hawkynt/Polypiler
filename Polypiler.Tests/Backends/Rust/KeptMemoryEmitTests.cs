using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A view kept in a field, a variable, a parameter or a result (<c>memory&lt;T&gt;</c>) that nothing writes, nor the array it is of
/// once it is made, is an array of its own in Rust (#4920, asymmetric/cross.js); any other is refused by name as before.
/// </summary>
[TestFixture]
public sealed class KeptMemoryEmitTests {

  private static IrModule Module(string source) {
    var imported = JavaScriptFrontend.Import("parts.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    return imported.Module!;
  }

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(Module(source)));

  private static string[] Problems(IrModule module) => [.. RustCrates.Check(module).Select(problem => $"{problem.Code} {problem.Message}")];

  private const string Part = """
    class Part {
      /** @param {uint8[]} v */
      constructor(v) { /** @type {uint8[]} */ this.v = v; /** @type {uint8[]} */ this.w = new Uint8Array(2); }
      /** @returns {int32} */
      first() { return this.v[0]; }
      PUT
    }
    /** @param {uint8[]} a */
    function clear(a) { a[1] = 0; }
    /** @param {uint8[]} a @returns {uint8[]} */
    function same(a) { return a; }

    """;

  private static string Body(string body)
    => Part.Replace("PUT", body.Contains(".put(", StringComparison.Ordinal) ? "/** @param {int32} k */\n put(k) { this.v[0] = k; }" : "", StringComparison.Ordinal) + "/** @param {int32} k @returns {int32} */\nexport function run(k) { const a = new Uint8Array([7, 8, 9, 10]); " + body + " }";

  [Test]
  public void AMemoryOfEveryPlace_IsAVector() {
    var text = Emitted(RustMemoryCases.Source);
    Assert.That(text, Does.Contain("v: Vec<u8>,"), text);
    Assert.That(text, Does.Contain("self.v = v.to_vec();"), "the constructor borrows the part and keeps a copy");
    Assert.That(text, Does.Contain("self.v[i as usize] as f64"), "an element is the vector's");
    Assert.That(text, Does.Contain("fn weigh(v: &[u8]) -> f64 {"), "a parameter is a slice");
    Assert.That(text, Does.Contain("let mut root: Option<Vec<u8>> = None;"), "an optional memory is an optional vector");
    Assert.That(text, Does.Contain("root = Some(made_guarded(n as f64));"), "a new array is given whole, not copied");
    Assert.That(text, Does.Not.Contain("t2: &"), "the temporary of a guarded read is gone");
  }

  [TestCase("const p = new Part(a.subarray(1, 3)); return p.first() + a[1];", TestName = "AnArrayOnlyReadAfterTheMemory")]
  [TestCase("a[1] = k; clear(a); const p = new Part(a.subarray(1, 3)); return p.first();", TestName = "AnArrayWrittenBeforeTheMemory")]
  [TestCase("let s = 0; for (let i = 0; i < k; ++i) { const t = new Uint8Array(4); t[0] = i; const p = new Part(t.subarray(0, 2)); s += p.first(); } return s;", TestName = "AnArrayOfTheRound_WrittenBeforeTheMemory")]
  [TestCase("const p = new Part(a.subarray(1)); const q = new Part(p.v.subarray(1)); return p.first() * 100 + q.first();", TestName = "AMemoryOfAMemory")]
  public void AMemoryNothingWrites_IsTaken(string body) {
    var module = Module(Body(body));
    Assert.That(module.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Any(field => field.Type.IsMemory), "the field is a memory");
    Assert.That(Problems(module), Is.Empty);
  }

  [TestCase("const p = new Part(a.subarray(1, 3)); a[1] = k; return p.first();", TestName = "AnArrayWrittenAfterTheMemory")]
  [TestCase("const p = new Part(a.subarray(1, 3)); clear(a); return p.first();", TestName = "AnArrayACalleeWritesAfterTheMemory")]
  [TestCase("const p = new Part(a.subarray(1, 3)); a[1]++; return p.first();", TestName = "AnArraySteppedAfterTheMemory")]
  [TestCase("const p = new Part(a.subarray(1, 3)); a.fill(k); return p.first();", TestName = "AnArrayFilledAfterTheMemory")]
  [TestCase("const p = new Part(a.subarray(1, 3)); a.set(new Uint8Array([1, 2]), 0); return p.first();", TestName = "AnArrayCopiedIntoAfterTheMemory")]
  [TestCase("const b = same(a); const p = new Part(a.subarray(1, 3)); b[1] = k; return p.first();", TestName = "AnArrayWrittenThroughAnotherName")]
  [TestCase("const t = a.subarray(1, 2); const p = new Part(a.subarray(1, 3)); t[0] = k; return p.first();", TestName = "AnArrayWrittenThroughAView")]
  [TestCase("let s = 0; for (let i = 0; i < k; ++i) { a[1] = i; const p = new Part(a.subarray(1, 3)); s += p.first(); } return s;", TestName = "AnArrayTheNextRoundWrites")]
  [TestCase("const p = new Part(a.subarray(1, 3)); p.put(k); return p.first() + a[1];", TestName = "AMemoryWrittenByAMethod")]
  [TestCase("const p = new Part(a.subarray(1, 3)); const rows = [a]; rows[0][1] = k; return p.first();", TestName = "AnArrayAListHolds")]
  [TestCase("const p = new Part(a.subarray(1, 3)); const f = (x) => { a[1] = x; }; f(k); return p.first();", TestName = "AnArrayAClosureWrites")]
  [TestCase("const o = new Part(a.subarray(0, 1)); const p = new Part(o.w.subarray(0, 1)); o.w[0] = k; return p.first();", TestName = "AnArrayOfAField")]
  public void AMemoryOfAnArrayThatMayBeWritten_IsRefused(string body) {
    var module = Module(Body(body));
    Assume.That(module.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Any(field => field.Type.IsMemory), "the field is a memory");
    Assert.That(Problems(module), Has.Some.StartsWith("PLY1550").And.Some.Contains("memory<u8>"));
  }

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _memory = IrType.Memory(IrType.U8);

  private static IrExpr View(IrType type, IrExpr of, params IrExpr[] range) => new IrIntrinsic(IrIntrinsicOp.ViewOf, type, [of, .. range]);

  private static IrConst Number(int value) => new(IrType.I32, value);

  private static IrFunction Function(string name, IrType result, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] body)
    => new(name, true, result, parameters, locals, new IrBlock(body));

  private static string Text(IrModule module) => RustCrates.ModuleText(RustCrates.Emit(module, level: Polypiler.Core.Optimize.OptimizationLevel.None));

  [Test]
  public void TheLengthAndACopyOfAMemory_AreTheVectors() {
    var (m, a) = (new IrLocal("m", IrType.ReadOnlyMemory(IrType.U8)), new IrLocal("a", _bytes));
    var module = new IrModule("parts", [
      Function("Length", IrType.I32, [a], [m], new IrDeclare(m, View(m.Type, new IrLocalRef(a), Number(1))), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(m)]))),
      Function("Copy", _bytes, [a], [m], new IrDeclare(m, View(m.Type, new IrLocalRef(a), Number(1))), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [new IrLocalRef(m)])))
    ]);
    var text = Text(module);
    Assert.That(text, Does.Contain("m.len() as i32").And.Contain("pub fn copy(a: &[u8]) -> Vec<u8> {"), text);
  }

  /// <summary>A parameter's array is the caller's: a memory of it that outlives the call is no copy the backend may take.</summary>
  [Test]
  public void AMemoryOfAParameter_IsTakenOnlyWhereItEndsWithTheCall() {
    var a = new IrLocal("a", _bytes);
    var kept = new IrModule("parts", [Function("Give", _memory, [a], [], new IrReturn(View(_memory, new IrLocalRef(a), Number(1))))]);
    Assert.That(Problems(kept), Has.Some.Contains("memory<u8>"));
    var m = new IrLocal("m", _memory);
    var read = new IrModule("parts", [Function("Read", IrType.U8, [a], [m], new IrDeclare(m, View(_memory, new IrLocalRef(a), Number(1))), new IrReturn(new IrArrayLoad(View(IrType.Span(IrType.U8), new IrLocalRef(m)), Number(0))))]);
    Assert.That(Problems(read), Is.Empty);
    var assigned = new IrModule("parts", [Function("Read", IrType.U8, [a], [m], new IrAssign(a, new IrNewArray(_bytes, Number(3))), new IrDeclare(m, View(_memory, new IrLocalRef(a), Number(1))), new IrReturn(new IrArrayLoad(View(IrType.Span(IrType.U8), new IrLocalRef(m)), Number(0))))]);
    Assert.That(Problems(assigned), Has.Some.Contains("memory<u8>"));
  }

  /// <summary>A module's memory in a global or a struct, or a class an interface names, keeps its type: no class can be declared anew there.</summary>
  [Test]
  public void AMemoryAnInterfaceNames_IsRefused() {
    var shape = new IrInterfaceType("IPart");
    shape.DefineMembers([], [new IrProperty("V", _memory)], []);
    var a = new IrLocal("a", _bytes);
    var m = new IrLocal("m", _memory);
    var module = new IrModule("parts", [Function("Length", IrType.I32, [a], [m], new IrDeclare(m, View(_memory, new IrLocalRef(a))), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(m)])))]) { Types = [shape] };
    Assert.That(Problems(module), Has.Some.Contains("memory<u8>"));
    Assert.That(Problems(module with { Types = [] }), Is.Empty);
  }

  private static IrModule Classes(string members) {
    var imported = CSharpFrontend.Import("Parts.cs", "using System; using System.Collections.Generic; public static class Demo { " + members + " }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    return imported.Module!;
  }

  private const string Run = "public static int Run(int k) { byte[] a = new byte[] { 7, 8, 9 }; ";

  /// <summary>A memory field no constructor stored is an empty memory, where an array field would hold none.</summary>
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P() { } } " + Run + "P p = new P(); return p.V.Length; }", TestName = "AFieldNoConstructorStores")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v, int k) { if (k > 1) this.V = v; } } " + Run + "return new P(a, k).V.Length; }", TestName = "AFieldOneBranchStores")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v, int k) { if (k > 1) return; this.V = v; } } " + Run + "return new P(a, k).V.Length; }", TestName = "AFieldStoredAfterAReturn")]
  [TestCase("class P { public int N; public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.N = this.V.Length; this.V = v; } } " + Run + "return new P(a).N; }", TestName = "AFieldReadBeforeItIsStored")]
  [TestCase("class P { public int N; public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.N = this.Size(); this.V = v; } public int Size() { return this.V.Length; } } " + Run + "return new P(a).N; }", TestName = "AFieldAMethodReadsBeforeItIsStored")]
  public void AFieldThatMayHoldNoMemory_IsRefused(string members) => Assert.That(Problems(Classes(members)), Has.Some.Contains("memory<u8>"));

  [TestCase("class M { public void Write(byte[] b, int n) { b[0] = (byte)n; } } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "P p = new P(a); new M().Write(a, k); return p.V.Span[0]; }", TestName = "AnArrayAMethodWrites")]
  [TestCase("class M { public M(byte[] b, int n) { b[0] = (byte)n; } } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "P p = new P(a); M m = new M(a, k); return p.V.Span[0] + (m == null ? 1 : 0); }", TestName = "AnArrayAConstructorWrites")]
  [TestCase("class M { public byte[] B; public M(byte[] b) { this.B = b; } } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "M m = new M(a); P p = new P(a); m.B[0] = (byte)k; return p.V.Span[0]; }", TestName = "AnArrayAConstructorKeeps")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "P p = new P(a); byte[] b; b = k > 1 ? a : new byte[3]; b[0] = 4; return p.V.Span[0]; }", TestName = "AnArrayAChoiceNames")]
  [TestCase("static byte[] Again(byte[] b, int n) { return n == 0 ? b : Again(b, n - 1); } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "P p = new P(a); Again(a, k)[0] = 4; return p.V.Span[0]; }", TestName = "AnArrayARecursionGivesBack")]
  public void AMemoryOfWrittenOrUnknownArrays_IsRefused(string members) => Assert.That(Problems(Classes(members)), Has.Some.Contains("memory<u8>"));

  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } public P(ReadOnlyMemory<byte> v, int k) : this(v.Slice(k)) { } } " + Run + "return new P(a, k).V.Length; }", TestName = "AConstructorThatChains")]
  [TestCase("class P { public int N; public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v, int n) { this.N = n; int twice = this.N * 2; this.N = twice; this.V = v; } } " + Run + "P p = new P(a, k); return p.V.Length + p.N; }", TestName = "AFieldStoredAfterOthers")]
  [TestCase("class B { public int N; public B(int n) { this.N = n; } } class P : B { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v, int n) : base(n) { this.V = v; } } " + Run + "P p = new P(a, k); return p.V.Length + p.N; }", TestName = "AFieldStoredAfterTheBase")]
  [TestCase("class B { public ReadOnlyMemory<byte> V; public B(ReadOnlyMemory<byte> v) { this.V = v; } } class P : B { public P(ReadOnlyMemory<byte> v) : base(v) { } } " + Run + "P p = new P(a); return p.V.Length + k; }", TestName = "AFieldTheBaseStores")]
  [TestCase("record R(ReadOnlyMemory<byte> V, int N) { public int Size => this.V.Length; } " + Run + "R r = new R(a, k); return r.Size + r.N; }", TestName = "ARecord")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public static readonly P One = new P(new byte[] { 1 }); public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "return P.One.V.Length + k; }", TestName = "AnObjectInAStaticField")]
  [TestCase("class O { public class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } public P Held; public O(P held) { this.Held = held; } } " + Run + "return new O(new O.P(a)).Held.V.Length + k; }", TestName = "ANestedClass")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "List<P> l = new List<P>(); for (int i = 0; i < k; i++) l.Add(new P(a)); int s = 0; foreach (P p in l) s += p.V.Length; P[] all = new P[1]; all[0] = l[0]; Dictionary<int, P> m = new Dictionary<int, P>(); m[1] = all[0]; foreach (KeyValuePair<int, P> e in m) s += e.Value.V.Length; return s; }", TestName = "CollectionsOfObjects")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "P p = new P(a); Func<P, int> f = x => x.V.Length + p.V.Length + k; return f(p); }", TestName = "AFunctionValue")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } class E : Exception { public P Part; public E(P part) : base(\"no\") { this.Part = part; } } " + Run + "try { if (k > 0) throw new E(new P(a)); return 0; } catch (E e) { return e.Part.V.Length; } }", TestName = "AnExceptionWithAMemory")]
  [TestCase("static IEnumerable<P> All(byte n) { for (byte i = 0; i < n; i++) yield return new P(new byte[] { i }); } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "int s = 0; foreach (P p in All(3)) s += p.V.Span[0]; return s + k; }", TestName = "AnIteratorOfObjects")]
  [TestCase("static bool Same(ReadOnlySpan<byte> v, ReadOnlySpan<byte> w) { return v.SequenceEqual(w); } " + Run + "ReadOnlyMemory<byte> m = a; ReadOnlyMemory<byte> n = k > 1 ? m : m.Slice(1); byte[] o = new byte[3]; m.Span.CopyTo(o); return Same(m.Span, n.Span) ? 1 : o[0]; }", TestName = "AViewPassedOn")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } class Q : P { public Q(ReadOnlyMemory<byte> v) : base(v) { } } " + Run + "P o = k > 1 ? new P(a) : new Q(a); Q q = o as Q; int s = o is Q ? 1 : 0; return q == null ? s : q.V.Length; }", TestName = "ATypeTest")]
  [TestCase("static P _last = null; class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "_last = new P(a); _last = new P(new byte[k]); return _last.V.Length; }", TestName = "AStaticFieldAssigned")]
  [TestCase("static void Put(ref P p, byte[] b) { p = new P(b.AsMemory(1).ToArray()); } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "P p = new P(a); Put(ref p, a); return p.V.Length + k; }", TestName = "AReferenceParameter")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "var fs = new List<Func<int>>(); for (int i = 0; i < k; i++) { P p = new P(a); fs.Add(() => p.V.Length); } int s = 0; foreach (var f in fs) s += f(); return s; }", TestName = "AFunctionValueOfEachRound")]
  [TestCase("class D : IDisposable { public ReadOnlyMemory<byte> W; public D(ReadOnlyMemory<byte> w) { this.W = w; } public void Dispose() { } } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "using (D d = new D(a)) { return d.W.Length + k; } }", TestName = "ADisposedObject")]
  [TestCase("class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "HashSet<P> h = new HashSet<P>(); h.Add(new P(a)); return h.Count + k; }", TestName = "ASetOfObjects")]
  [TestCase("static async System.Threading.Tasks.Task<P> Later(byte n) { return new P(new byte[] { n }); } static async System.Threading.Tasks.Task<int> Of(byte n) { P p = await Later(n); return p.V.Length; } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "return k; }", TestName = "AnAsyncResult")]
  [TestCase("static byte[] Made(int n) { byte[] b = new byte[n]; for (int i = 0; i < n; i++) b[i] = (byte)i; return b; } static byte[] Chosen(int n) { return n > 2 ? Made(n) : new byte[2]; } class M { public byte[] Fresh(int n) { return Chosen(n); } } class P { public ReadOnlyMemory<byte> V; public P(ReadOnlyMemory<byte> v) { this.V = v; } } " + Run + "M m = new M(); return new P(m.Fresh(k)).V.Length + new P(Chosen(k)).V.Span[0]; }", TestName = "AnArrayAMethodMakes")]
  public void AMemoryOfAnyPlace_IsGone(string members) => Assert.That(Problems(Classes(members)), Has.None.Contains("memory<"));

  /// <summary>Two memories of one array are equal as references, which copies would not be.</summary>
  [Test]
  public void AMemoryCompared_IsRefused() {
    var (a, m) = (new IrLocal("a", _bytes), new IrLocal("m", _memory));
    var module = new IrModule("parts", [Function("Same", IrType.Bool, [a], [m], new IrDeclare(m, View(_memory, new IrLocalRef(a))), new IrReturn(new IrReferenceEquals(new IrLocalRef(m), new IrLocalRef(m))))]);
    Assert.That(Problems(module), Has.Some.Contains("memory<u8>"));
  }

  /// <summary>A view behind a test that throws (<c>Unpack</c> of asymmetric/cross.js): the guard, then the view, whichever branch throws.</summary>
  [TestCase(true, "if n > 2 {\n        panic!(", TestName = "AnExceptionOrAView_IsAGuardAndTheView")]
  [TestCase(false, "if n <= 2 {\n        panic!(", TestName = "AViewOrAnException_IsAGuardAndTheView")]
  public void AViewBehindAnException_IsAGuardAndTheView(bool throwsFirst, string guard) {
    var (a, n, v) = (new IrLocal("a", _bytes), new IrLocal("n", IrType.I32), new IrLocal("v", IrType.ReadOnlySpan(IrType.U8)));
    var thrown = new IrThrowExpression(v.Type, new IrNew(IrType.Object(IrExceptionClass.ArgumentException), IrExceptionClass.Constructor(IrExceptionClass.ArgumentException, 1), [new IrStrConst("no part")]));
    var view = View(v.Type, new IrLocalRef(a), Number(1));
    IrExpr Chosen() => new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(n), Number(2)), throwsFirst ? thrown : view, throwsFirst ? view : thrown);
    var read = new IrReturn(new IrArrayLoad(new IrLocalRef(v), Number(0)));
    var declared = new IrModule("parts", [Function("Head", IrType.U8, [a, n], [v], new IrDeclare(v, Chosen()), read)]);
    Assert.That(Text(declared), Does.Contain(guard).And.Contain("let v: &[u8] = ply_view_from(a, 1);"));
    var assigned = new IrModule("parts", [Function("Head", IrType.U8, [a, n], [v], new IrDeclare(v, View(v.Type, new IrLocalRef(a))), new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(n), Number(9)), new IrBlock([new IrAssign(v, Chosen())]), null), read)]);
    Assert.That(Text(assigned), Does.Contain("v = ply_view_from(a, 1);"));
  }

  /// <summary>A choice of two views has no exception to take out of it: it stays one.</summary>
  [Test]
  public void AChoiceOfTwoViews_StaysOne() {
    var (a, n, v) = (new IrLocal("a", _bytes), new IrLocal("n", IrType.I32), new IrLocal("v", IrType.ReadOnlySpan(IrType.U8)));
    var choice = new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(n), Number(2)), View(v.Type, new IrLocalRef(a), Number(1)), View(v.Type, new IrLocalRef(a), Number(2)));
    var module = new IrModule("parts", [Function("Head", IrType.U8, [a, n], [v], new IrDeclare(v, choice), new IrReturn(new IrArrayLoad(new IrLocalRef(v), Number(0))))]);
    Assert.That(Problems(module), Has.Some.Contains("a view of Conditional"));
  }

  /// <summary>A list of arrays copied from an array written out is the list of its elements, each as the list holds its rows.</summary>
  [Test]
  public void AListCopiedFromALiteral_HoldsItsRowsAsTheListDoes() {
    var text = Emitted("""
      function total(parts) { let s = 0; for (const p of parts) if (p !== null) s += p.length; return s; }
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        const a = new Uint8Array([7, 8, 9]);
        const grown = [new Uint8Array(k)]; grown.push(null);
        return total(grown) + total([a]) + total([a, null]) + k;
      }
      """);
    Assert.That(text, Does.Contain("Some(").And.Not.Contain("].to_vec()"), text);
  }

}
