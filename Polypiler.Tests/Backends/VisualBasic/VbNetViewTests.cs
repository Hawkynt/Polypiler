using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Views;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Views as <c>ArraySegment(Of T)</c> in Visual Basic .NET (#3267): the fixtures of spans and memories,
/// compiled by Roslyn with the options of the project, compute what the C# compiler's build of them
/// computes, IR no source gives what the interpreter computes, and each row of the lowering table of
/// <c>docs/architecture/VISUALBASIC-BACKEND.md</c> has its form.
/// </summary>
[TestFixture]
public sealed class VbNetViewTests {

  private static readonly IrType Bytes = IrType.Array(IrType.U8);
  private static readonly IrType View = IrType.Span(IrType.U8);

  private static readonly VisualBasicProfile Old = VisualBasicProfile.Parse("vbnet/vb16.9/net4.8");

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrConst I(long value) => new(IrType.I32, value);

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrModule Module(IrType result, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] statements)
    => new("M", [new IrFunction("F", true, result, [.. parameters], [.. locals], new IrBlock(statements))]);

  private static IrModule Imported(string methods)
    => PrototypeFixture.Import("S.cs", "using System; public static class S { " + methods + " }");

  /// <summary>The file of a module exactly as given, without the passes that would rewrite the form under test.</summary>
  private static string Written(IrModule module, VisualBasicProfile? profile = null) {
    profile ??= VisualBasicProfile.VbNetLatest;
    Assert.That(VisualBasicEmitter.Check(module, profile), Is.Empty);
    return VisualBasicEmitter.Emit(module, profile)[0].Content;
  }

  /// <summary>A module translated and compiled; what is written for an older framework runs on this .NET as well.</summary>
  private static (System.Reflection.Assembly Assembly, string Source) Built(IrModule module, bool modern, bool removeIntegerChecks) {
    var translation = VbNetFixtures.Translate(module, (modern ? VisualBasicProfile.VbNetLatest : Old) with { RemoveIntegerChecks = removeIntegerChecks });
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return (VbNetFixtures.Load(translation.Source!, null, removeIntegerChecks), translation.Source!);
  }

  private static void Compare(IrModule module, IEnumerable<PrototypeCall> calls) {
    foreach (var modern in new[] { true, false })
      foreach (var removed in new[] { true, false }) {
        var (assembly, source) = Built(module, modern, removed);
        Assert.Multiple(() => {
          foreach (var call in calls)
            Assert.That(SpanFixtures.Outcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call}\n{source}");
        });
      }
  }

  /// <summary>Test design 1, 3, 5, 6 and 8: every call of the span fixture gives what .NET's spans give.</summary>
  [Test]
  public void TheSpanFixture_ComputesWhatDotNetComputes([Values] bool modern, [Values] bool removeIntegerChecks) {
    var (assembly, source) = Built(SpanFixtures.Imported("Spans"), modern, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var call in SpanFixtures.Calls())
        Assert.That(SpanFixtures.Outcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(SpanFixtures.DotNet("Spans", call)), $"{call}\n{source}");
    });
  }

  /// <summary>Test design 1 and 2: a memory a class keeps, the one nothing was stored into included.</summary>
  [Test]
  public void TheMemoryFixture_ComputesWhatDotNetComputes([Values] bool modern, [Values] bool removeIntegerChecks) {
    var (assembly, source) = Built(SpanFixtures.Imported("MemoryHolder"), modern, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var call in SpanFixtures.HolderCalls())
        Assert.That(SpanFixtures.Outcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(SpanFixtures.DotNet(SpanFixtures.Holder, call)), $"{call}\n{source}");
    });
  }

  /// <summary>Test design 6: every operation on each element type.</summary>
  [Test]
  public void EveryOperation_ComputesWhatTheInterpreterComputes() {
    var module = ViewBackendTests.EveryOperation();
    PrototypeCall Call<T>(string type, T value, params T[] array) where T : notnull => new("F" + type, [array, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, value]) { Returns = typeof(T[]) };
    Compare(module, [
      Call<sbyte>("i8", -5, -128, 127, 3), Call<byte>("u8", 5, 200, 255, 3), Call<short>("i16", -300, short.MinValue, short.MaxValue), Call<ushort>("u16", 40000, 65535, 1),
      Call("i32", -70000, int.MinValue, int.MaxValue), Call("u32", 0x89ABCDEFu, uint.MaxValue, 1u), Call("i64", long.MinValue, long.MaxValue, -2L), Call("u64", ulong.MaxValue, 0x8000000000000001ul, 1ul),
      Call("f32", 1.5f, -2.5f, float.MaxValue), Call("f64", -0.1, double.Epsilon, 1e300), Call("i32", 1, 5), Call<byte>("u8", 1)
    ]);
  }

  /// <summary>Test design 2 and 3: starts, lengths and indices on, inside and outside the bounds of an array and of a view.</summary>
  [TestCase("public static int F(byte[] a, int s, int n) { var v = a.AsSpan(s, n); v[0] = 9; return v.Length * 100 + a[1]; }", TestName = "Visual Basic view: of an array")]
  [TestCase("public static int F(byte[] a, int s, int n) { var v = a.AsSpan(1).Slice(s, n); return v.Length * 100 + v[v.Length - 1]; }", TestName = "Visual Basic view: of a view")]
  [TestCase("public static int F(byte[] a, int s, int n) { var v = a.AsSpan(s); v[n]++; --v[n]; v[n] += 3; return v[n] * 100 + v[n]++; }", TestName = "Visual Basic view: an element stepped")]
  [TestCase("public static int F(byte[] a, int s, int n) { a.AsSpan(s, n).CopyTo(a.AsSpan(1, 2)); return a[1] * 100 + a[2]; }", TestName = "Visual Basic view: copied")]
  [TestCase("public static int F(byte[] a, int s, int n) { var t = a.AsSpan(s, n).TryCopyTo(a.AsSpan(1, 2)); a.AsSpan(0, 1).Fill(7); return t ? a[1] : -a[0]; }", TestName = "Visual Basic view: tried")]
  [TestCase("public static int F(byte[] a, int s, int n) { var b = a[s..]; b[0] = 77; return a[0] + b.Length * n; }", TestName = "Visual Basic view: a part copied out")]
  [TestCase("static Span<byte> G(byte[] a, int s) => a.AsSpan(s); public static int F(byte[] a, int s, int n) { G(a, s).Fill(3); G(a, s).CopyTo(a); return G(a, s)[n] + a[0]; }", TestName = "Visual Basic view: given and used at once")]
  public void AView_TrapsAndComputesAsTheInterpreterDoes(string methods)
    => Compare(Imported(methods), from start in new[] { -1, 0, 1, 3, 4, 5 } from length in new[] { -1, 0, 1, 2, 3, 4, 5 } select new PrototypeCall("F", [new byte[] { 1, 2, 3, 4 }, start, length]));

  /// <summary>Test design 2: a view of a negative number of new elements.</summary>
  [TestCase(-1)]
  [TestCase(0)]
  [TestCase(2)]
  public void AnAllocation_HasItsLengthOrThrows(int length) {
    var n = new IrLocal("n", IrType.I32);
    Compare(Module(IrType.I32, [n], [], new IrReturn(Op(IrIntrinsicOp.ViewLength, IrType.I32, Op(IrIntrinsicOp.StackAlloc, View, R(n))))), [new PrototypeCall("F", [length])]);
  }

  /// <summary>Test design 4: a <c>UInteger</c> above the largest <c>Integer</c> is outside every view, not a negative number the conversion traps on.</summary>
  [Test]
  public void APosition_OutsideInteger_IsOutsideTheView([Values(IrIntrinsicOp.ViewOf, IrIntrinsicOp.Slice)] IrIntrinsicOp op) {
    var (array, at) = (new IrLocal("a", Bytes), new IrLocal("at", IrType.U32));
    IrExpr source = op == IrIntrinsicOp.ViewOf ? R(array) : Op(IrIntrinsicOp.ViewOf, View, R(array));
    var module = Module(IrType.U8, [array, at], [], new IrReturn(new IrArrayLoad(Op(op, View, source, R(at)), I(0))));
    Compare(module, new[] { 0u, 3u, 4u, 5u, 0x7FFFFFFFu, 0x80000000u, 0xFFFFFFFFu }.Select(value => new PrototypeCall("F", [new byte[] { 1, 2, 3, 4 }, value])));
  }

  private static readonly IrType[] Loaded = [IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.F32, IrType.F64];

  /// <summary>Test design 5: a number read and written at the ends of a view that is a part of its array, either byte order.</summary>
  [Test]
  public void AnEndianAccess_StaysInsideTheView([ValueSource(nameof(Loaded))] IrType type, [Values] bool little) {
    var (array, at, view) = (new IrLocal("a", Bytes), new IrLocal("at", IrType.I32), new IrLocal("v", View));
    var load = Op(little ? IrIntrinsicOp.LoadLittle : IrIntrinsicOp.LoadBig, type, R(view), new IrBinary(IrBinaryOp.Add, R(at), I(1)));
    var module = Module(type, [array, at], [view],
      new IrDeclare(view, Op(IrIntrinsicOp.ViewOf, View, R(array), I(2), I(9))),
      new IrExprStmt(Op(little ? IrIntrinsicOp.StoreBig : IrIntrinsicOp.StoreLittle, IrType.Void, R(view), R(at), load)),
      new IrReturn(load));
    Compare(module, new[] { -2, -1, 0, 1, 2, 4, 5, 6, 7, 8, 9 }.Select(position => new PrototypeCall("F", [new byte[] { 255, 254, 0x81, 0x92, 3, 4, 5, 0x86, 7, 8, 9, 10, 251 }, position])));
  }

  /// <summary>Test design 7: the value is evaluated before the place is checked, so its own trap is the one that is seen.</summary>
  [Test]
  public void AStore_EvaluatesItsValueFirst([Values(0, 1)] int divisor, [Values(0, 99)] int position) {
    var (array, at, by, view) = (new IrLocal("a", Bytes), new IrLocal("at", IrType.I32), new IrLocal("by", IrType.I32), new IrLocal("v", View));
    var module = Module(IrType.Void, [array, at, by], [view],
      new IrDeclare(view, Op(IrIntrinsicOp.ViewOf, View, R(array))),
      new IrExprStmt(Op(IrIntrinsicOp.StoreLittle, IrType.Void, R(view), R(at), new IrBinary(IrBinaryOp.Divide, I(7), R(by)))));
    foreach (var profile in new[] { VisualBasicProfile.VbNetLatest, Old }) {
      var source = Written(module, profile);
      var function = VbNetFixtures.Procedure(VbNetFixtures.Load(source), "F");
      TestDelegate call = () => function.Invoke(null, [new byte[4], position, divisor]);
      if (divisor == 0)
        Assert.That(call, Throws.InnerException.TypeOf<DivideByZeroException>(), source);
      else if (position == 0)
        Assert.That(call, Throws.Nothing, source);
      else
        Assert.That(call, Throws.InnerException.TypeOf<ArgumentOutOfRangeException>(), source);
    }
  }

  /// <summary>A property of a memory type that nothing was stored into is empty, whichever way the language writes the property.</summary>
  [Test]
  public void AMemoryProperty_StartsEmpty([Values("vbnet/vb9", "vbnet/vb16.9")] string profile, [Values("get; set;", "get;")] string accessors) {
    var module = PrototypeFixture.Import("S.cs", "using System; public sealed class C { public Memory<byte> P { " + accessors + " } } public static class S { public static int F() { var c = new C(); return c.P.Slice(0).ToArray().Length; } }");
    var translation = VbNetFixtures.Translate(module, VisualBasicProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(translation.Source!), "F").Invoke(null, []), Is.Zero, translation.Source);
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>Test design 9: every profile compiles against the reference assemblies of its framework without a warning.</summary>
  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void EveryProfile_Compiles(string name) {
    var profile = VisualBasicProfile.Parse(name);
    var references = ReferenceAssemblies.Of(profile.Framework!.Name);
    Assert.Multiple(() => {
      foreach (var module in new[] { ViewBackendTests.EveryOperation(), SpanFixtures.Imported("Spans"), SpanFixtures.Imported("MemoryHolder") }) {
        var translation = VbNetFixtures.Translate(module, profile);
        Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
        Assert.That(VbNetFixtures.Complaints(translation.Source!, profile, references), Is.Empty, translation.Source);
      }
    });
  }

  /// <summary>The lowering table: the framework's own member where it has one, a helper below.</summary>
  [TestCase("New System.ArraySegment(Of Byte)(a)\n", "New System.ArraySegment(Of Byte)(a)\n", TestName = "Visual Basic view form: a whole array")]
  [TestCase("v = New System.ArraySegment(Of Byte)(a).Slice(1, 2)\n", "v = PlySlice(New System.ArraySegment(Of Byte)(a), 1, 2)\n", TestName = "Visual Basic view form: a part of an array")]
  [TestCase("v = v.Slice(1)\n", "v = PlySliceFrom(v, 1)\n", TestName = "Visual Basic view form: a slice")]
  [TestCase("v = New System.ArraySegment(Of Byte)(New Byte(3) {})\n", "v = New System.ArraySegment(Of Byte)(New Byte(3) {})\n", TestName = "Visual Basic view form: allocated")]
  [TestCase("v.CopyTo(w)\n", "PlyViewCopy(v, w)\n", TestName = "Visual Basic view form: copied")]
  [TestCase("Call New System.ArraySegment(Of Byte)(a).CopyTo(w)\n", "PlyViewCopy(New System.ArraySegment(Of Byte)(a), w)\n", TestName = "Visual Basic view form: an array copied")]
  [TestCase("System.MemoryExtensions.AsSpan(v).Fill(CByte(5))\n", "PlyViewFill(v, CByte(5))\n", TestName = "Visual Basic view form: filled")]
  [TestCase("System.MemoryExtensions.AsSpan(a, 1, 2).Fill(CByte(6))\n", "PlyViewFill(PlySlice(New System.ArraySegment(Of Byte)(a), 1, 2), CByte(6))\n", TestName = "Visual Basic view form: a part of an array filled")]
  [TestCase("PlyViewSet(v, 0, PlyViewGet(w, 1))\n", "PlyViewSet(v, 0, PlyViewGet(w, 1))\n", TestName = "Visual Basic view form: an element")]
  [TestCase("PlyStep(v.Array(PlyViewIndex(v, 0)), True, False)\n", "PlyStep(v.Array(PlyViewIndex(v, 0)), True, False)\n", TestName = "Visual Basic view form: an element stepped")]
  [TestCase("System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(System.MemoryExtensions.AsSpan(v, 0), 5UI)\n", "PlyStoreView(v, 0, CULng(5UI), 4, True)\n", TestName = "Visual Basic view form: a word written")]
  [TestCase("PlyWriteUInt32BigEndian(v, 0, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(System.MemoryExtensions.AsSpan(a, 0)))\n",
    "PlyStoreView(v, 0, CULng(CUInt(PlyLoadView(New System.ArraySegment(Of Byte)(a), 0, 4, True))), 4, False)\n", TestName = "Visual Basic view form: a word read and written")]
  [TestCase("If(System.MemoryExtensions.SequenceEqual(Of Byte)(System.MemoryExtensions.AsSpan(v), System.MemoryExtensions.AsSpan(w)), v.ToArray(), w.ToArray())\n",
    "If(PlyViewEqual(v, w), PlyViewToArray(v), PlyViewToArray(w))\n", TestName = "Visual Basic view form: compared and copied out")]
  public void AnOperation_HasItsForm(string modern, string old) {
    var (a, v, w) = (new IrLocal("a", Bytes), new IrLocal("v", View), new IrLocal("w", View));
    IrExpr Whole() => Op(IrIntrinsicOp.ViewOf, View, R(a));
    IrExprStmt Do(IrIntrinsicOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));
    var module = Module(Bytes, [a], [v, w],
      new IrDeclare(w, Whole()),
      new IrDeclare(v, Whole()),
      new IrAssign(v, Op(IrIntrinsicOp.ViewOf, View, R(a), I(1), I(2))),
      new IrAssign(v, Op(IrIntrinsicOp.Slice, View, R(v), I(1))),
      new IrAssign(v, Op(IrIntrinsicOp.StackAlloc, View, I(4))),
      Do(IrIntrinsicOp.ViewCopy, R(v), R(w)),
      Do(IrIntrinsicOp.ViewCopy, Whole(), R(w)),
      Do(IrIntrinsicOp.ViewFill, R(v), new IrConst(IrType.U8, 5)),
      Do(IrIntrinsicOp.ViewFill, Op(IrIntrinsicOp.ViewOf, View, R(a), I(1), I(2)), new IrConst(IrType.U8, 6)),
      new IrStore(R(v), I(0), new IrArrayLoad(R(w), I(1))),
      new IrExprStmt(new IrStep(new IrArrayLoad(R(v), I(0)), true, false, false)),
      Do(IrIntrinsicOp.StoreLittle, R(v), I(0), new IrConst(IrType.U32, 5)),
      Do(IrIntrinsicOp.StoreBig, R(v), I(0), Op(IrIntrinsicOp.LoadLittle, IrType.U32, Whole(), I(0))),
      new IrReturn(new IrConditional(Op(IrIntrinsicOp.ViewEqual, IrType.Bool, R(v), R(w)), Op(IrIntrinsicOp.ViewToArray, Bytes, R(v)), Op(IrIntrinsicOp.ViewToArray, Bytes, R(w)))));
    Assert.That(Written(module), Does.Contain(modern));
    Assert.That(Written(module, Old), Does.Contain(old));
    Assert.That(VbNetFixtures.Complaints(Written(module), VisualBasicProfile.VbNetLatest), Is.Empty);
  }

  /// <summary>Test design 10: what would read or write something else than the source is refused by name.</summary>
  [TestCase("volatile", "PLY2656", "type 'volatile span<i32>'")]
  [TestCase("reinterpret", "PLY2657", "'Reinterpret of span<u8> as span<u32>'")]
  [TestCase("step", "PLY2657", "'a step of an element of a computed view'")]
  public void WhatNoSegmentCanDo_IsRefused(string kind, string code, string text) {
    var a = new IrLocal("a", kind == "volatile" ? IrType.Span(IrType.I32).Volatile() : Bytes);
    var words = IrType.Span(IrType.U32);
    var module = kind switch {
      "volatile" => Module(IrType.I32, [a], [], new IrReturn(Op(IrIntrinsicOp.ViewLength, IrType.I32, R(a)))),
      "reinterpret" => Module(IrType.I32, [a], [], new IrReturn(Op(IrIntrinsicOp.ViewLength, IrType.I32, Op(IrIntrinsicOp.Reinterpret, words, Op(IrIntrinsicOp.ViewOf, View, R(a)))))),
      _ => Module(IrType.Void, [a], [], new IrExprStmt(new IrStep(new IrArrayLoad(new IrCall("G", View, [R(a)]), I(0)), true, false, false)))
    };
    if (kind == "step")
      module = module with { Functions = [.. module.Functions, Module(View, [a], [], new IrReturn(Op(IrIntrinsicOp.ViewOf, View, R(a)))).Functions[0] with { Name = "G" }] };
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest).Select(problem => problem.ToString()), Has.Some.Contains(code).And.Some.Contains(text));
  }

}
