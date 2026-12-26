using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// Operands in VBScript run once and from left to right (#3396): an index is written into the check and
/// into the access, a step runs before the statement, and VBScript reads a variable passed to a function
/// only after the arguments to its right have run.
/// </summary>
[TestFixture]
public sealed class VBScriptEvaluationOnceTests {

  private const string Source = """
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    public struct P { public int X; }
    public struct Q { public P In; }
    public sealed class Box { public int[] Items = new int[3]; public int N; public Box Self() { this.N = this.N + 1; return this; } public int Add(int x) { this.N = this.N + x; return this.N; } }
    [Flags] public enum E { None = 0, One = 1, Two = 2 }
    public static class T {
      static int _calls;
      static int _global;
      static int[] _table = new int[] { 5, 6, 7 };
      static int Next() { _calls = _calls + 1; _global = _global + 1; return 0; }
      static int[] Make() { _calls = _calls + 1; return new int[] { 4, 5 }; }
      static string Text() { _calls = _calls + 1; return "abcabc"; }
      static E Flag() { _calls = _calls + 1; return E.Two; }
      static int Broken() { throw new InvalidOperationException("broken"); }
      static int Two(int x, int y) { return x * 10 + y; }
      static int Swap(int[] a) { a[0] = 9; return 1; }
      static int Sum(int[] a, int x) { return a[0] + a[1] + x; }
      static int Of(P p, int x) { return p.X * 10 + x; }
      static P Made() { _calls = _calls + 1; var p = new P(); p.X = 3; return p; }
      public static int Store() { _calls = 0; var a = new int[4]; a[Next()] = 1; return a[0] * 10 + _calls; }
      public static int Load() { _calls = 0; var a = new int[] { 3, 4 }; var b = a[Next()]; return b * 10 + _calls; }
      public static int StepTwice() { _calls = 0; var a = new int[4]; a[Next()]++; return a[0] * 10 + _calls; }
      public static int Compound() { _calls = 0; var a = new int[] { 3 }; a[Next()] += 4; return a[0] * 10 + _calls; }
      public static int Element() { _calls = 0; var p = new P[2]; p[Next()].X = 4; return p[0].X * 10 + _calls; }
      public static int OfCall() { _calls = 0; var b = Make()[1]; return b * 10 + _calls; }
      public static int OfGlobal() { _calls = 0; var b = _table[Next()]; return b * 10 + _calls; }
      public static int OfField() { _calls = 0; var h = new Box(); h.Items[Next()] = 8; h.Items[1] = h.Items[Next()]; return h.Items[1] * 10 + _calls; }
      public static int OfView() { _calls = 0; var a = new int[3]; var s = a.AsSpan(); s[Next()] = 5; s[Next()]++; return a[0] * 10 + _calls; }
      public static int OfCaptured() { _calls = 0; var a = new int[3]; Func<int> f = () => a[0]; a[Next()] = 5; return f() * 10 + _calls; }
      public static string Tail() { _calls = 0; var s = Text().Substring(Next() + 2); return s + _calls; }
      public static int Last() { _calls = 0; var at = Text().LastIndexOf("c", StringComparison.Ordinal); return at * 10 + _calls; }
      public static bool HasFlag() { _calls = 0; var e = E.Two; return e.HasFlag(Flag()) && _calls == 1; }
      public static int Stepped() { var a = new int[4]; var i = 0; a[i] = ++i; return a[0] * 10 + a[1]; }
      public static int SteppedElement() { var p = new P[2]; var i = 0; p[i].X = ++i; return p[0].X * 10 + p[1].X; }
      public static int SteppedInner() { var q = new Q[2]; var i = 0; q[i].In.X = ++i; return q[0].In.X * 10 + q[1].In.X; }
      public static int Arguments() { var i = 1; return Two(i, ++i); }
      public static int BothStepped() { var i = 1; return Two(i++, i++); }
      public static int GlobalArgument() { _global = 3; return Two(_global, Next()); }
      public static int GlobalSum() { _global = 3; return _global + Next() + _global; }
      public static bool GlobalCompared() { _global = 3; return _global == Next() + 3; }
      public static int ElementArgument() { var a = new int[2]; return Two(a[0], Swap(a)); }
      public static int CapturedArgument() { var n = 1; Func<int> f = () => { n = n + 1; return n; }; return Two(n, f()); }
      public static int FieldArgument() { var h = new Box(); return Two(h.N, h.Add(2)); }
      public static int CallThenChoice(bool c) { _global = 0; return Two(Next() + 1, c ? _global : 5); }
      public static int CallThenLoad() { var a = new int[] { 1, 2 }; return Two(Swap(a), a[0]); }
      public static int ArrayThenCall() { _calls = 0; return Sum(Make(), _calls > 0 ? _calls : 7); }
      public static int StructThenChoice(bool c) { _calls = 0; return Of(Made(), c ? _calls : 7); }
      public static int Receiver() { var h = new Box(); return h.Self().Add(h.N > 0 ? 5 : 1); }
      public static int Listed() { _calls = 0; var l = new List<int> { 1, 2 }; l[Next()] = 7; return l[Next()] * 10 + _calls; }
      static int Mark(byte[] b) { b[0] = 9; return 1; }
      static int Elements(int x, P[] p, int[] a) { return x * 100 + p.Length * 10 + a.Length; }
      public static int Assigned() { var x = 0; return Two(x = 5, x = 6) * 10 + x; }
      public static int BytesArgument() { var b = new byte[] { 7, 0 }; return Two(BinaryPrimitives.ReadUInt16LittleEndian(b), Mark(b)); }
      public static int GlobalStepped() { _global = 3; return Two(_global, _global++) * 10 + _global; }
      public static int CallThenBoth(bool c) { _global = 0; return Two(Next() + 1, Two(1, c && _global > 0 ? 1 : 0)); }
      public static int CallThenArrays() { _calls = 0; return Elements(Next() + 1, new P[2], new int[3]); }
      public static int CallThenStruct() { _global = 0; return Of(new P { X = _global + 1 }, Next()) + Of(Made(), _global); }
      static readonly int[] _constants = new int[] { 4, 6 };
      public static int CallThenSum() { _global = 0; return Two(Next() + 1, _global + Next()); }
      public static int OfTable() { return Two(_constants[1], Next()); }
      public static int ViewArgument() { var b = new byte[] { 7, 0 }; Span<byte> s = b; return Two(BinaryPrimitives.ReadUInt16LittleEndian(s), Mark(b)) * 100 + Two(s.Length, Mark(b)); }
      public static int Filled() { _global = 3; var a = new int[2]; Array.Fill(a, _global + Next()); return a[1]; }
      public static int Outside(int i) { _calls = 0; var a = new int[2]; try { a[i] = Next(); } catch (Exception) { return 100 + _calls; } return _calls; }
      public static int BrokenIndex() { var a = new int[2]; try { a[Broken()] = 4; } catch (InvalidOperationException) { return a[0]; } return 1; }
      public static int BrokenArgument() { _calls = 0; var a = new int[2]; try { a[0] = Two(Broken(), a[1] > 0 ? 1 : Next()); } catch (InvalidOperationException) { return _calls; } return 9; }
    }
    """;

  /// <summary>The calls, with what .NET gives.</summary>
  private static readonly (string Function, object[] Arguments, object Expected)[] _calls = [
    ("Store", [], 11), ("Load", [], 31), ("StepTwice", [], 11), ("Compound", [], 71), ("Element", [], 41), ("OfCall", [], 51), ("OfGlobal", [], 51),
    ("OfField", [], 82), ("OfView", [], 62), ("OfCaptured", [], 51), ("Tail", [], "cabc2"), ("Last", [], 51), ("HasFlag", [], true),
    ("Stepped", [], 10), ("SteppedElement", [], 10), ("SteppedInner", [], 10), ("Arguments", [], 12), ("BothStepped", [], 12),
    ("GlobalArgument", [], 30), ("GlobalSum", [], 7), ("GlobalCompared", [], true), ("ElementArgument", [], 1), ("CapturedArgument", [], 12),
    ("FieldArgument", [], 2), ("CallThenChoice", [true], 11), ("CallThenChoice", [false], 15), ("CallThenLoad", [], 19), ("ArrayThenCall", [], 10),
    ("StructThenChoice", [true], 31), ("StructThenChoice", [false], 37), ("Receiver", [], 6), ("Listed", [], 72), ("Filled", [], 3),
    ("CallThenSum", [], 11), ("OfTable", [], 60), ("ViewArgument", [], 7121), ("Assigned", [], 566), ("BytesArgument", [], 71), ("GlobalStepped", [], 334), ("CallThenBoth", [true], 21), ("CallThenBoth", [false], 20), ("CallThenArrays", [], 123), ("CallThenStruct", [], 41),
    ("Outside", [1], 1), ("Outside", [2], 101), ("Outside", [-1], 101), ("BrokenIndex", [], 0), ("BrokenArgument", [], 0)
  ];

  private static IrModule Module() => ImportCSharpRaw(Source);

  [Test]
  public void EveryCall_IsWrittenAndTheInterpreterAgreesWithDotNet() {
    var module = Module();
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.Multiple(() => {
      foreach (var (function, arguments, expected) in _calls)
        Assert.That(IrInterpreter.Call(module, function, arguments), Is.EqualTo(expected), $"{function}({string.Join(", ", arguments)})");
    });
  }

  [Test]
  [Category("EndToEnd")]
  public void EveryCall_RunsAsDotNet() {
    static string Call((string Function, object[] Arguments, object Expected) call)
      => $"WScript.Echo \"{call.Function} \" & test_fmt({call.Function}({string.Join(", ", call.Arguments.Select(argument => Convert.ToString(argument, CultureInfo.InvariantCulture)))}))";
    var lines = RunLines(LegalizedEmit(Module()), string.Join('\n', _calls.Select(Call)));
    Assert.That(lines, Is.EqualTo(_calls.Select(call => $"{call.Function} {FormatExpected(call.Expected)}")));
  }

  private static string Body(string statements)
    => Emit(ImportCSharpRaw($"public static class T {{ static int Next() {{ return 0; }} static int Two(int x, int y) {{ return x + y; }} public static int F(int i) {{ {statements} }} }}")).Split("Function F(")[1].Split("End Function")[0];

  [Test]
  public void AnIndexWithACall_IsHeldInAVariable()
    => Assert.That(Body("var a = new int[2]; a[Next()] = 1; return a[0];"), Does.Contain("ply_e1 = Next_v()\n  Call ply_chk_idx(a, ply_e1)\n  a(ply_e1) = 1\n"));

  /// <summary>What nothing disturbs is written where it stands: a constant, a variable, arithmetic, and calls VBScript runs from left to right.</summary>
  [TestCase("var a = new int[2]; a[i] = 1; return a[i + 1];")]
  [TestCase("return Two(Next(), Next());")]
  [TestCase("return Two(i, Next());")]
  [TestCase("var a = new int[2]; return Two(a[0], i++);")]
  [TestCase("return Next() + Two(1, i);")]
  public void WhatNothingDisturbs_NeedsNoVariable(string statements)
    => Assert.That(Body(statements), Does.Not.Contain("ply_e").And.Not.Contain("ply_l"));

  /// <summary>A step of an element, as an expression of the IR: its index is written four times.</summary>
  [TestCase(true, 41)]
  [TestCase(false, 40)]
  [Category("EndToEnd")]
  public void AStepOfAnElement_EvaluatesItsIndexOnce(bool calls, int expected) {
    var ints = IrType.Array(IrType.I32);
    var array = L("a", ints);
    var count = new IrGlobal("Count", IrType.I32, I(0));
    var next = Function("Next", IrType.I32, [], new IrGlobalAssign(count, Bin(IrBinaryOp.Add, new IrGlobalRef(count), I(1))), new IrReturn(I(1)));
    var step = new IrStep(new IrArrayLoad(R(array), calls ? new IrCall("Next", IrType.I32, []) : I(1)), true, false, false);
    var module = new IrModule("M", [next, Function("F", IrType.I32, [],
      new IrDeclare(array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, ints, [I(1), I(3)])),
      new IrExprStmt(step),
      new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrArrayLoad(R(array), I(1)), I(10)), new IrGlobalRef(count))))]) { Globals = [count] };
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(expected));
    Assert.That(RunLines(Emit(module), "WScript.Echo F()"), Is.EqualTo(new[] { expected.ToString(CultureInfo.InvariantCulture) }));
  }

}
