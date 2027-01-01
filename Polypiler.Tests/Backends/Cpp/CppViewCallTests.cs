using System;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The arrays of views across calls (#3884): what a function that is called may replace is held beside the view, or
/// for the call where the view is its argument; a view a call returns of it is refused.
/// </summary>
[TestFixture]
public sealed class CppViewCallTests {

  private const string Helpers = "static byte[] Make(int n) { var r = new byte[n]; r[0] = 1; return r; } static int Sum(ReadOnlySpan<byte> x) { var s = 0; for (var i = 0; i < x.Length; ++i) s = s * 3 + x[i]; return s; } ";

  /// <summary>A class with a buffer, one that replaces it and one that does not.</summary>
  private const string Box = "class Box { public byte[] Buf = new byte[] { 1, 2 }; public int Count; public Box() { } public Box(int n) { this.Buf = new byte[n]; this.Fill(n); } private void Fill(int n) { this.Buf = new byte[n]; } public void Renew(int n) { this.Buf = Make(n); } public void Twice(int n) { if (n > 0) this.Twice(n - 1); else this.Renew(3); } public int Two() { ++this.Count; return 2; } public Span<byte> Tail(int n) => this.Buf.AsSpan(n); public byte[] All() => this.Buf; public ReadOnlySpan<byte> Rest(int n) => n > 1 ? this.All().AsSpan(1) : this.Tail(1); } ";

  private static string Emitted(string members) {
    var module = Legalize(Import(members), CppProfile.Cpp20);
    return CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
  }

  private static IrModule Import(string members) => ImportCSharp("using System; using System.Collections.Generic; public static class C { " + Helpers + Box + members + " }");

  private static string[] Refusals(string members) => [.. CppEmitter.Check(Legalize(Import(members), CppProfile.Cpp20), CppProfile.Cpp20).Select(problem => problem.Message)];

  [TestCase("public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; b.Renew(n); return Sum(p); }", TestName = "a method")]
  [TestCase("public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; b.Twice(n); return Sum(p); }", TestName = "a method that calls itself and another")]
  [TestCase("static int Other(Box b) { b.Buf = Make(4); return 1; } public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; return Other(b) + Sum(p) + n; }", TestName = "a function")]
  [TestCase("private static Box _g = new Box(); static void Renew(int n) { _g = new Box(n); } public static int F(int n) { Span<byte> p = _g.Buf; Renew(n); return Sum(p); }", TestName = "a static object")]
  [TestCase("static void Put(byte[][] a) { a[0] = Make(4); } public static int F(int n) { var a = new[] { Make(n), Make(2) }; Span<byte> p = a[0]; Put(a); return Sum(p); }", TestName = "an element of an array")]
  [TestCase("static void Drop(List<byte[]> a) { a.Clear(); } public static int F(int n) { var a = new List<byte[]> { Make(n) }; Span<byte> p = a[0]; Drop(a); return Sum(p); }", TestName = "an element of a list")]
  [TestCase("static void Renew(ref byte[] a) { a = Make(4); } public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; Renew(ref b.Buf); return Sum(p) + n; }", TestName = "a field by reference")]
  [TestCase("private static Box _g = new Box(); static void Renew(ref Box a) { a = new Box(4); } public static int F(int n) { Span<byte> p = _g.Buf; Renew(ref _g); return Sum(p) + n; }", TestName = "a static object by reference")]
  [TestCase("static void Renew(ref byte[] a) { a = Make(4); } public static int F(int n) { var a = new[] { Make(n) }; Span<byte> p = a[0]; Renew(ref a[0]); return Sum(p) + n; }", TestName = "an element by reference")]
  [TestCase("abstract class Tool { public abstract void Run(Box b); } sealed class Idle : Tool { public override void Run(Box b) { } } sealed class Busy : Tool { public override void Run(Box b) { b.Renew(3); } } public static int F(int n) { var b = new Box(); Tool t = new Idle(); if (n > 1) t = new Busy(); Span<byte> p = b.Buf; t.Run(b); return Sum(p); }", TestName = "an override")]
  [TestCase("interface ITool { void Run(Box b); } class Idle : ITool { public virtual void Run(Box b) { } } sealed class Busy : Idle { public override void Run(Box b) { b.Renew(3); } } public static int F(int n) { var b = new Box(); ITool t = new Idle(); if (n > 1) t = new Busy(); Span<byte> p = b.Buf; t.Run(b); return Sum(p); }", TestName = "an override of a method of an interface")]
  [TestCase("static void Run(Action a) { a(); } public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; Run(() => b.Renew(n)); return Sum(p); }", TestName = "a closure")]
  [TestCase("static void Run(Action<int> a) { a(3); } static int G(Box b, Action<int> a) { Span<byte> p = b.Buf; Run(a); return Sum(p); } public static int F(int n) { var b = new Box(); return G(b, b.Renew) + n; }", TestName = "a bound method")]
  [TestCase("private static Box _b = new Box(); static void Renew(int n) { _b.Renew(n); } static int G(Action<int> a) { Span<byte> p = _b.Buf; a(3); return Sum(p); } public static int F(int n) => G(Renew) + n;", TestName = "a function as a value")]
  [TestCase("private static Box _b = new Box(); public static void Renew(int n) { _b.Renew(n); } public static int F(Action<int> a) { Span<byte> p = _b.Buf; a(3); return Sum(p); }", TestName = "a function value of the caller")]
  [TestCase("sealed class Res : IDisposable { private readonly Box _b; public Res(Box b) { this._b = b; } public void Dispose() { this._b.Renew(3); } } public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; using (var r = new Res(b)) { p[0] = (byte)n; } return Sum(p); }", TestName = "the end of a resource")]
  [TestCase("static IEnumerable<int> Steps(Box b) { yield return 1; b.Renew(3); yield return 2; } static int Total(IEnumerable<int> steps) { var s = 0; foreach (var x in steps) s += x; return s; } static int G(Box b, IEnumerable<int> steps) { Span<byte> p = b.Buf; var s = 0; foreach (var x in steps) s += x; return s + Sum(p); } public static int F(int n) { var b = new Box(); return G(b, Steps(b)) + n + Total(Steps(b)); }", TestName = "the steps of a sequence")]
  [TestCase("sealed class Late { public Late(Box b) { b.Renew(3); } } public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; var l = new Late(b); return Sum(p) + n; }", TestName = "a constructor that changes another object")]
  public void AnArrayACalledFunctionReplaces_StandsBesideItsView(string members) => Assert.That(Emitted(members), Does.Contain("p_array = "));

  [TestCase("public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; p[0] = 3; return Sum(p) * b.Two() + n; }", TestName = "a method that writes another field")]
  [TestCase("public static int F(int n) { var b = new Box(); b.Renew(n); Span<byte> p = b.Buf; p[0] = 3; return Sum(p); }", TestName = "a call in front of the view")]
  [TestCase("public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; p[0] = 3; var c = new Box(n); return Sum(p) + c.Two(); }", TestName = "a constructor that fills its own object")]
  [TestCase("public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; if (n > 99) throw new InvalidOperationException(\"x\"); return Sum(p); }", TestName = "an exception of the library")]
  [TestCase("static int Each(Func<int, int> f) => f(2); public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf; return Sum(p) + Each(k => k + 1) + n; }", TestName = "a function value that writes nothing")]
  [TestCase("public static int F(int n) { var b = new Box(); return Sum(b.Buf) + b.Two() + n; }", TestName = "an argument of a function that writes nothing")]
  public void AnArrayNoCalledFunctionReplaces_GetsNoVariable(string members) => Assert.That(Emitted(members), Does.Not.Contain("_array ").And.Not.Contain("_array)"));

  [TestCase("static int Use(Box b, ReadOnlySpan<byte> x) { b.Renew(4); return Sum(x); } public static int F(int n) { var b = new Box(); return Use(b, b.Buf) + n; }", TestName = "a field")]
  [TestCase("static int Use(Box b, ReadOnlySpan<byte> x) { b.Renew(4); return Sum(x); } public static int F(int n) { var b = new Box(); return Use(b, n > 1 ? b.Buf.AsSpan(1) : b.Buf) + n; }", TestName = "either of two")]
  [TestCase("sealed class Slow { public byte[]? Late; public byte[] Buf = new byte[2]; public int Use(ReadOnlySpan<byte> x) { this.Late = null; this.Buf = Make(3); return Sum(x); } } public static int F(int n) { var b = new Slow(); b.Late = Make(n); return b.Use(b.Late!); }", TestName = "a field that may be null")]
  [TestCase("sealed class Two { public byte[] A = new byte[2]; public byte[] B = new byte[3]; public int Use(ReadOnlySpan<byte> x) { this.A = Make(3); return Sum(x); } } public static int F(int n) { var b = new Two(); return b.Use(n > 1 ? b.A : b.B); }", TestName = "one of two fields")]
  [TestCase("static int Use(Box b, ReadOnlySpan<byte> x) { b.Renew(4); return Sum(x); } public static int F(int n) { Func<int, int> f = k => { var b = new Box(); return Use(b, b.Buf) + k; }; return f(n); }", TestName = "in a closure")]
  public void AnArrayTheCallItselfReplaces_IsHeldForTheCall(string members) => Assert.That(Emitted(members), Does.Contain("lent_array = "));

  /// <summary>Where the operands need variables to keep their order, the array has one already.</summary>
  [TestCase("static int Other(Box b) { b.Buf = Make(4); return 1; } public static int F(int n) { var b = new Box(); Span<byte> p = b.Buf.AsSpan(Other(b)); return Sum(p) + n; }", "held_1 = b->buf;", TestName = "a function in the value of the view")]
  [TestCase("static int Use(int k, ReadOnlySpan<byte> x, int m) => Sum(x) + k + m; static int Renewed(Box b) { b.Renew(4); return 1; } public static int F(int n) { var b = new Box(); return Use(n, b.Buf, Renewed(b)); }", "held_1_array = b->buf;", TestName = "a later argument replaces it")]
  public void AnArrayReplacedWhileTheOperandsAreEvaluated_IsHeld(string members, string held) => Assert.That(Emitted(members), Does.Contain(held));

  [TestCase("public static int F(int n) { var b = new Box(); var p = b.Tail(1); b.Renew(n); return Sum(p); }", TestName = "of a method")]
  [TestCase("public static int F(int n) { var b = new Box(); var p = b.Rest(n); b.Renew(n); return Sum(p); }", TestName = "of a method that calls others")]
  [TestCase("public static int F(int n) { var b = new Box(); ReadOnlySpan<byte> p = n > 1 ? b.Tail(1) : b.Rest(n); b.Renew(n); return Sum(p); }", TestName = "of either of two methods")]
  [TestCase("static Span<byte> Of(Box b) => b.Buf; public static int F(int n) { var b = new Box(); var p = Of(b).Slice(1); b.Renew(n); return Sum(p); }", TestName = "of a function")]
  [TestCase("static Span<byte> Of(Box b) => b.Buf; public static int F(int n) { var b = new Box(); var p = Of(b); b.Buf = Make(n); return Sum(p); }", TestName = "replaced by the function itself")]
  [TestCase("static Span<byte> Of(Box b) => b.Buf; public static int F(int n) { var b = new Box(); var p = Of(b); var q = p; b.Renew(n); return Sum(q); }", TestName = "kept by a second view")]
  [TestCase("static Span<byte> Of(Box b) => b.Buf; static int Use(Box b, ReadOnlySpan<byte> x) { b.Renew(4); return Sum(x); } public static int F(int n) { var b = new Box(); return Use(b, Of(b)) + n; }", TestName = "given to the call that replaces it")]
  [TestCase("private static Box _g = new Box(); static Span<byte> Of(int n) => _g.Buf.AsSpan(n); public static int F(int n) { var p = Of(1); _g = new Box(n); return Sum(p); }", TestName = "of a static object")]
  [TestCase("static Span<byte> Of(byte[][] a, int n) { var row = a[n]; return row; } public static int F(int n) { var a = new[] { Make(n) }; var p = Of(a, 0); a[0] = Make(2); return Sum(p); }", TestName = "of an element")]
  [TestCase("static Span<byte> Of(List<byte[]> a, int n) => a[n]; public static int F(int n) { var a = new List<byte[]> { Make(n) }; var p = Of(a, 0); a.Clear(); return Sum(p); }", TestName = "of an element of a list")]
  public void AReturnedViewOfWhatIsReplaced_IsRefused(string members)
    => Assert.That(Refusals(members), Has.Some.Contain("'a view a call makes of an array that is replaced meanwhile'"));

  [TestCase("public static int F(int n) { var b = new Box(); var p = b.Tail(1); return Sum(p) + b.Two() + n; }", TestName = "nothing replaced")]
  [TestCase("public static int F(int n) { var b = new Box(); b.Renew(n); var p = b.Rest(n); return Sum(p); }", TestName = "replaced before")]
  [TestCase("static Span<byte> Skip(Span<byte> x) => x.Slice(1); public static int F(int n) { var a = Make(n + 1); var b = new Box(); var p = Skip(a); b.Renew(n); return Sum(p); }", TestName = "a view of what the function gave")]
  public void AReturnedViewOfWhatStays_IsWritten(string members) => Assert.That(Refusals(members), Is.Empty);

  /// <summary>A new array given to a function that writes it and returns a view of it lasts as long as the expression that reads the view (#4695).</summary>
  [TestCase("static Span<byte> Of(byte[] a) => a; public static int F(int n) => Sum(Of(Make(n)));", "of(ply_kept(make(n)))", TestName = "of a function")]
  [TestCase("static Span<byte> Of(byte[] a) => a; public static int F(int n) => Of(Make(n))[n - 1];", "of(ply_kept(make(n)))", TestName = "an element of it")]
  [TestCase("static Span<byte> Of(byte[] a) => a; public static int F(int n) => Sum(Of(new byte[] { (byte)n, 2 }));", "of(ply_kept(std::array<std::uint8_t, 2>{", TestName = "of an array with its elements")]
  [TestCase("static ReadOnlySpan<byte> Of(byte[] a) { a[0] = 3; return a; } public static int F(int n) => Sum(Of(Make(n)));", "of(ply_kept(make(n)))", TestName = "a view that is only read")]
  [TestCase("static Span<byte> Of(byte[] a, int n) => a.AsSpan(n); public static int F(int n) => Sum(Of(Of(Make(n), 1).ToArray(), 1));", "of(ply_kept(make(n)), 1)", TestName = "in the argument of another one")]
  [TestCase("sealed class Tool { public Span<byte> Of(byte[] a) { a[0] = 3; return a; } } public static int F(int n) { var t = new Tool(); return Sum(t.Of(Make(n))); }", "t->of(ply_kept(make(n)))", TestName = "of a method of an object")]
  public void ANewArrayACallReturnsAViewOf_LastsAsLongAsTheExpression(string members, string written)
    => Assert.That(Emitted(members), Does.Contain(written).And.Not.Contain("ply_arg"));

  [TestCase("static int First(byte[] a) { a[0] = 3; return a[0]; } public static int F(int n) => First(Make(n));", "auto ply_arg1 = make(n);", TestName = "a number returned")]
  [TestCase("static Span<byte> Of(byte[] a) => a; public static int F(int n) { var a = Make(n); return Sum(Of(a)); }", "of(a)", TestName = "a variable")]
  [TestCase("static ReadOnlySpan<byte> Of(byte[] a) => a; public static int F(int n) => Sum(Of(Make(n)));", "of(make(n))", TestName = "a parameter that is only read")]
  public void AnArgumentNoViewIsReturnedOf_IsWrittenAsBefore(string members, string written)
    => Assert.That(Emitted(members), Does.Contain(written).And.Not.Contain("ply_kept"));

  private static string[] FieldsWritten(IrModule module, string function)
    => [.. new CppCalledWrites(module).Of(module.Functions.Single(candidate => candidate.Name.EndsWith(function, StringComparison.Ordinal)).Body.Statements).Fields.Select(field => field.Name).Order(StringComparer.Ordinal)];

  [Test]
  public void AStepOfASequence_MayBeFollowedByAnyFunction()
    => Assert.That(FieldsWritten(Import("static IEnumerable<int> Steps(int n) { yield return n; } public static int F(int n) { var s = 0; foreach (var x in Steps(n)) s += x; return s; }"), "Steps"), Is.EqualTo(new[] { "Buf", "Count" }));

  [Test]
  public void WhatIsAwaited_MayRunAnyFunction() {
    var task = L("task", IrType.Async(IrType.I32));
    var module = Import("public static int F(int n) => n;");
    module = module with { Functions = [.. module.Functions, new IrFunction("Wait", false, task.Type, [task], [], Block(new IrReturn(new IrAwait(R(task)))))] };
    Assert.That(FieldsWritten(module, "Wait"), Is.EqualTo(new[] { "Buf", "Count" }));
  }

  [TestCase(false, new string[0]), TestCase(true, new[] { "Buf", "Count" })]
  public void AFunctionValueOfTheCaller_RunsWhatThePublicFunctionsWrite(bool isGiven, string[] fields) {
    var run = IrType.Function(IrType.Void);
    var (own, given) = (L("own", run), L("given", IrType.Optional(run)));
    var module = Import("public static int F(int n) => n; static void Renew(Box b) { b.Renew(b.Two()); }");
    var caller = new IrFunction("Caller", true, IrType.Void, isGiven ? [given] : [], [own], Block(new IrDeclare(own, null), new IrExprStmt(new IrInvoke(IrType.Void, R(own), []))));
    module = module with { Functions = [.. module.Functions.Select(function => function with { IsPublic = function.Name.EndsWith("Renew", StringComparison.Ordinal) }), caller] };
    Assert.That(FieldsWritten(module, "Caller"), Is.EqualTo(fields));
  }

  /// <summary>A value with statements in front of it, whose array may be missing: both views hold theirs, the argument needs nothing.</summary>
  [Test]
  public void AViewOfAnArrayThatMayBeMissing_IsHeldBehindTheStatementsOfItsValue() {
    var (bytes, view) = (IrType.Array(IrType.U8), IrType.ReadOnlySpan(IrType.U8));
    var (a, p, q, x) = (L("a", IrType.Optional(bytes)), L("p", view), L("q", view), L("x", view));
    IrExpr View(IrExpr array) => new IrIntrinsic(IrIntrinsicOp.ViewOf, view, [array]);
    IrExpr Length(IrExpr of) => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [of]);
    var made = new IrBlockValue(Block(new IrDeclare(q, View(new IrNewArray(bytes, I(3))))), View(new IrUnwrap(R(a))));
    var module = new IrModule("M", [
      Function("Use", IrType.I32, [x], [new IrReturn(Length(R(x)))]),
      Function("F", IrType.I32, [a], [new IrDeclare(p, made), new IrAssign(a, new IrSome(new IrNewArray(bytes, I(1)))), new IrReturn(Bin(IrBinaryOp.Add, Length(R(p)), new IrCall("Use", IrType.I32, [View(new IrUnwrap(R(a)))])))]),
      Function("G", view, [a], [new IrReturn(View(new IrUnwrap(R(a))))])
    ]);
    module = module with { Functions = [module.Functions[0], module.Functions[1] with { Locals = [.. module.Functions[1].Locals, q] }, module.Functions[2]] };
    var held = CppViewOwners.Hold(module, (_, construct) => Assert.Fail(construct));
    Assert.That(held.Functions[1].Locals.Select(local => local.Name), Is.SupersetOf(new[] { "pArray", "qArray" }).And.None.StartsWith("lent"));
    Assert.That(held.Functions[0], Is.SameAs(module.Functions[0]));
    Assert.That(held.Functions[2], Is.SameAs(module.Functions[2]));
  }

  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Calls {
      private abstract class Tool { public abstract void Run(Box b, int n); }
      private sealed class Idle : Tool { public override void Run(Box b, int n) { b.Count += n; } }
      private sealed class Busy : Tool { public override void Run(Box b, int n) { b.Renew(n); } }
      private sealed class Res : IDisposable { private readonly Box _b; public Res(Box b) { _b = b; } public void Dispose() { _b.Renew(5); } }
      private sealed class Box {
        public byte[] Buf = new byte[] { 1, 2, 3, 4 };
        public int Count;
        public void Renew(int n) { Buf = Make(n); }
        public int Write(int n) { Span<byte> p = Buf; Renew(n); p[0] = (byte)n; p[3]++; return Sum(p) + Sum(Buf); }
        public int Grow(int n) { ReadOnlySpan<byte> p = Buf; for (var i = 0; i < n; ++i) { var next = new byte[Buf.Length + 1]; Buf.AsSpan().CopyTo(next); next[i] = (byte)(p[i % 4] + i); Store(next); } return Sum(p) + Sum(Buf); }
        private void Store(byte[] next) { Buf = next; }
        public int Self(ReadOnlySpan<byte> x, int n) { Renew(n); return Sum(x) + Sum(Buf); }
        public int Own(int n) => Self(Buf, n) + Self(Buf.AsSpan(1), n + 1);
        public int Loop(int n) { var s = 0; for (var i = 1; i < 4; ++i) s = s * 5 + Self(i % 2 == 0 ? Buf : Buf.AsSpan(1), n + i); return s; }
        public Span<byte> Tail(int n) => Buf.AsSpan(n);
      }
      private static Box Global = new Box();
      private static int Made;
      public static void Reset() { Made = 0; Global = new Box(); }
      private static byte[] Make(int n) { ++Made; var r = new byte[n]; for (var i = 0; i < n; ++i) r[i] = (byte)(i + n + Made % 3); return r; }
      private static int Sum(ReadOnlySpan<byte> x) { var s = 0; for (var i = 0; i < x.Length; ++i) s = s * 3 + x[i]; return s; }
      private static void SetGlobal(int n) { Global = new Box(); Global.Renew(n); }
      private static void SetRow(byte[][] rows, int n) { rows[1] = Make(n); }
      private static void Drop(List<byte[]> rows) { rows.RemoveAt(0); }
      private static void Set(ref byte[] a, int n) { a = Make(n); }
      private static void Call(Action<int> a, int n) { a(n); }
      private static IEnumerable<int> Steps(Box b, int n) { yield return n; b.Renew(n); yield return n * 2; }
      private static int Three(int k, ReadOnlySpan<byte> x, int m) => Sum(x) * 3 + k + m;
      private static int Renewed(Box b, int n) { b.Renew(n); return n; }
      public static int Written(int n) => new Box().Write(n);
      public static int Grown(int n) => new Box().Grow(n);
      public static int Owned(int n) => new Box().Own(n);
      public static int Looped(int n) => new Box().Loop(n);
      public static int OfGlobal(int n) { Span<byte> p = Global.Buf; SetGlobal(n); p[0]++; return Sum(p) + Sum(Global.Buf); }
      public static int OfRow(int n) { var rows = new[] { Make(2), Make(3) }; Span<byte> p = rows[1]; SetRow(rows, n); p[0]++; return Sum(p) + Sum(rows[1]); }
      public static int OfList(int n) { var rows = new List<byte[]> { Make(n), Make(3) }; Span<byte> p = rows[0]; Drop(rows); p[0]++; return Sum(p) + Sum(rows[0]); }
      public static int ByReference(int n) { var b = new Box(); Span<byte> p = b.Buf; Set(ref b.Buf, n); p[0]++; return Sum(p) + Sum(b.Buf); }
      public static int Overridden(int n) { var b = new Box(); Tool t = new Idle(); if (n % 2 != 0) t = new Busy(); Span<byte> p = b.Buf; t.Run(b, n); p[0]++; return Sum(p) + Sum(b.Buf) + b.Count; }
      public static int Closure(int n) { var b = new Box(); Span<byte> p = b.Buf; Call(k => b.Renew(k), n); p[0]++; return Sum(p) + Sum(b.Buf); }
      public static int Bound(int n) { var b = new Box(); Span<byte> p = b.Buf; Call(b.Renew, n); p[0]++; return Sum(p) + Sum(b.Buf); }
      public static int Disposed(int n) { var b = new Box(); Span<byte> p = b.Buf; using (var r = new Res(b)) { p[1] = (byte)n; } p[0]++; return Sum(p) + Sum(b.Buf); }
      public static int Stepped(int n) { var b = new Box(); var steps = Steps(b, n); Span<byte> p = b.Buf; var s = 0; foreach (var x in steps) s = s * 3 + x; p[0]++; return s + Sum(p) + Sum(b.Buf); }
      public static int Later(int n) { var b = new Box(); return Three(n, b.Buf, Renewed(b, n)) + Sum(b.Buf); }
      public static int InClosure(int n) { Func<int, int> f = k => { var b = new Box(); return b.Self(b.Buf, k) + k; }; return f(n) + f(n + 1); }
      private static Span<byte> Mark(byte[] a) { a[0] = 7; return a; }
      private static ReadOnlySpan<byte> MarkRead(byte[] a) { a[0] = 6; return a; }
      private static Span<byte> Pick(byte[] a, byte[] b, int n) { a[1] = 3; b[1] = 4; return n % 2 == 0 ? a.AsSpan() : b.AsSpan(1); }
      private static Span<byte> Again(byte[] a, int n) { a[n] = (byte)n; return n == 0 ? a.AsSpan(1) : Again(a, n - 1); }
      private static int Two(ReadOnlySpan<byte> x, int k, ReadOnlySpan<byte> y) { var s = k; for (var i = 0; i < x.Length; ++i) s = s * 3 + x[i] - y[i]; return s; }
      private static int Put(Span<byte> x) { x[1]++; return x[1] + x[0]; }
      public static int NewRead(int n) => Sum(MarkRead(Make(n))) + Mark(Make(n))[n - 1];
      public static int NewPicked(int n) => Sum(Pick(Make(n), Make(n + 1), n)) * 5 + Made;
      public static int NewAgain(int n) => Sum(Again(Make(n), n - 1));
      public static int NewTwice(int n) => Two(Mark(Make(n)), Made, Mark(Make(n + 2)));
      public static int NewWritten(int n) => Put(Mark(Make(n + 1)).Slice(n % 2));
      public static int NewElements(int n) => Sum(Mark(new byte[] { 1, (byte)n, 3 }));
      public static int NewChosen(int n) => n % 2 == 0 ? Sum(Mark(Make(n))) : n + Sum(MarkRead(Make(n + 1)));
      public static int NewStepped(int n) { var s = 0; for (var i = 1; i < 4; ++i) s += Sum(Mark(Make(n + i))) + i; return s; }
      public static int NewTested(int n) { var s = 2; while (Sum(Mark(Make(s))) % 5 != n % 5) ++s; return s; }
      public static int NewInClosure(int n) { Func<int, int> f = k => Sum(Mark(Make(k))) + n; return f(n) + f(n + 1); }
      public static int NewCopied(int n) { var a = Mark(Make(n)).ToArray(); a[1]++; return Sum(a); }
      public static int NewMissed(int n) { try { return Mark(Make(n))[n]; } catch (IndexOutOfRangeException) { return -n; } }
      public static int Seen(int n) { var b = new Box(); b.Renew(n); var p = b.Tail(1); p[0] = 9; return Sum(b.Buf); }
    }
    """;

  private static readonly int[] _numbers = [2, 3, 5, 8, 13];

  /// <summary>What .NET 10 gives for the functions of the program and <see cref="_numbers"/>.</summary>
  private const string DotNet = """
    Written: 99 170 951 31404 11559211
    Grown: 661 2029 18931 517810 125911075
    Owned: 145 394 4231 155854 55137019
    Looped: 4534 14541 166180 6097213 2139183104
    OfGlobal: 98 142 869 31241 11558913
    OfRow: 88 123 742 27955 10761746
    OfList: 86 136 935 33413 12090339
    ByReference: 98 142 869 31241 11558913
    Overridden: 172 142 869 178 11558913
    Closure: 98 142 869 31241 11558913
    Bound: 98 142 869 31241 11558913
    Disposed: 869 878 896 923 968
    Stepped: 108 157 894 31281 11558978
    Later: 191 237 968 31346 11559028
    InClosure: 204 438 4002 144456 51018450
    NewRead: 27 82 795 24612 7307327
    NewPicked: 62 347 3712 130267 35207892
    NewAgain: 1 5 58 1636 398574
    NewTwice: 6 15 123 3282 797163
    NewWritten: 13 14 18 19 34
    NewElements: 72 75 81 90 105
    NewChosen: 25 248 2489 26782 22719101
    NewStepped: 1200 3789 37344 1136667 328031916
    NewTested: 8 3 2 3 3
    NewInClosure: 117 375 3723 113721 32949339
    NewCopied: 26 87 892 27511 8015888
    NewMissed: -2 -3 -5 -8 -13
    Seen: 18 69 838 30427 10495946
    """;

  /// <summary>Every function by the interpreter and by C++, whose use of freed storage AddressSanitizer reports.</summary>
  [Test, Category("Slow")]
  public void EveryCall_GivesTheValuesOfDotNet([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(Program), profile);
    var expected = DotNet.ReplaceLineEndings("\n");
    var (calls, interpreted) = (new StringBuilder(), new StringBuilder());
    foreach (var name in expected.Split('\n').Select(line => line.Split(':')[0])) {
      calls.Append(CultureInfo.InvariantCulture, $"  show(\"{name}\", calls::{CppNaming.Snake(name)});\n");
      interpreted.Append(name).Append(':');
      foreach (var n in _numbers)
        interpreted.Append(' ').Append(Eval(module, name, n));
      interpreted.Append('\n');
    }

    var output = CompileAndRun(module, profile, $$"""
      #include "calls.hpp"
      #include <iostream>

      void show(const char* name, std::int32_t (*call)(std::int32_t)) {
        std::cout << name << ':';
        for (std::int32_t n : {{{string.Join(", ", _numbers)}}}) {
          calls::reset();
          std::cout << ' ' << call(n);
        }
        std::cout << '\n';
      }

      int main() {
      {{calls}}}
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.Multiple(() => {
      Assert.That(interpreted.ToString().TrimEnd(), Is.EqualTo(expected));
      Assert.That(output.TrimEnd(), Is.EqualTo(expected));
    });
  }

}
