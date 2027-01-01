using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// Arrays an intrinsic changes in VBScript (#3381): <c>ViewFill</c> of a view made on the spot fills
/// the array itself, and an array VBScript would pass by value - of a field, of a captured or a
/// viewed variable, of a conditional - is written back.
/// </summary>
[TestFixture]
public sealed class VBScriptFillTests {

  private const string Source = """
    using System;
    public sealed class Box { public int[] Items = new int[4]; public byte[] Bytes = new byte[4]; }
    public static class T {
      static int[] _shared = new int[4];
      static int _calls;
      static int Count(int value) { _calls = _calls + 1; return value; }
      static int[] Filled(int[] a, int v) { a.AsSpan().Fill(v); return a; }
      static int Sum(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) s = s * 10 + a[i]; return s; }
      public static int Returned() { var a = new int[3]; var b = Filled(a, 7); b[0] = 1; return Sum(a) * 1000 + Sum(b); }
      public static int NoElements() { var a = new int[0]; a.AsSpan().Fill(1); return a.Length; }
      public static int Local() { var a = new int[4]; a.AsSpan(1, 2).Fill(5); return Sum(a); }
      public static int Rest() { var a = new int[4]; a.AsSpan(3).Fill(5); a.AsSpan(4, 0).Fill(6); return Sum(a); }
      public static int Whole() { var a = new int[4]; a.AsSpan(0, 4).Fill(2); return Sum(a); }
      public static int OfGlobal() { _shared.AsSpan(1, 2).Fill(5); return Sum(_shared); }
      public static int Field() { var h = new Box(); h.Items.AsSpan(2).Fill(3); return Sum(h.Items); }
      public static int FieldFill() { var h = new Box(); Array.Fill(h.Items, 4); return Sum(h.Items); }
      public static int FieldClear() { var h = new Box(); h.Items[1] = 4; Array.Clear(h.Items); return Sum(h.Items); }
      public static int FieldCopy() { var h = new Box(); var s = new int[] { 1, 2, 3, 4 }; Array.Copy(s, 1, h.Items, 0, 3); return Sum(h.Items); }
      public static int Captured() { var a = new int[3]; Func<int> f = () => Sum(a); a.AsSpan(1).Fill(9); return f(); }
      public static int Viewed() { var a = new int[3]; var s = a.AsSpan(); Array.Fill(a, 8); a.AsSpan(1, 1).Fill(2); return s[0] * 100 + s[1] * 10 + a[2]; }
      public static int Chosen(bool c) { var a = new int[2]; var b = new int[2]; Array.Fill(c ? a : b, 6); return Sum(a) * 100 + Sum(b); }
      public static int Effect() { _calls = 0; var a = new int[3]; a.AsSpan(1, 2).Fill(Count(4)); return Sum(a) * 10 + _calls; }
      public static double Doubles() { var a = new double[2]; a.AsSpan().Fill(1.5); return a[0] + a[1]; }
      public static int Bytes() { var h = new Box(); h.Bytes.AsSpan().Fill(200); return h.Bytes[0] + h.Bytes[3]; }
      public static int Outside(int start, int count) { var a = new int[4]; try { a.AsSpan(start, count).Fill(1); } catch (Exception) { return Sum(a) + 50000; } return Sum(a); }
      public static int OutsideRest(int start) { var a = new int[4]; try { a.AsSpan(start).Fill(1); } catch (Exception) { return Sum(a) + 50000; } return Sum(a); }
      static int Broken() { throw new InvalidOperationException("broken"); }
      public static int BrokenValue() { var h = new Box(); h.Items[0] = 3; try { h.Items.AsSpan(0, 2).Fill(Broken()); } catch (InvalidOperationException) { return Sum(h.Items); } return 1; }
      public static int BrokenFill() { var h = new Box(); h.Items[0] = 3; try { Array.Fill(h.Items, Broken()); } catch (InvalidOperationException) { return Sum(h.Items); } return 1; }
      public static int OutsideEffect() { _calls = 0; var a = new int[4]; try { a.AsSpan(3, 2).Fill(Count(1)); } catch (Exception) { return Sum(a) + 50000 + _calls; } return Sum(a); }
    }
    """;

  /// <summary>The calls, with what .NET gives.</summary>
  private static readonly (string Function, object[] Arguments, object Expected)[] _calls = [
    ("Returned", [], 177177), ("NoElements", [], 0), ("Local", [], 550), ("Rest", [], 5), ("Whole", [], 2222),
    ("OfGlobal", [], 550), ("Field", [], 33), ("FieldFill", [], 4444), ("FieldClear", [], 0), ("FieldCopy", [], 2340),
    ("Captured", [], 99), ("Viewed", [], 828), ("Chosen", [true], 6600), ("Chosen", [false], 66), ("Effect", [], 441),
    ("Doubles", [], 3.0), ("Bytes", [], 400), ("Outside", [2, 3], 50000), ("Outside", [0, 4], 1111), ("Outside", [4, 0], 0),
    ("Outside", [-1, 1], 50000), ("Outside", [1, -1], 50000), ("OutsideRest", [5], 50000), ("OutsideRest", [4], 0), ("OutsideEffect", [], 50000), ("BrokenValue", [], 3000), ("BrokenFill", [], 3000)
  ];

  private static IrModule Module() => ImportCSharpRaw(Source);

  [Test]
  public void EveryFill_IsWrittenAndTheInterpreterAgreesWithDotNet() {
    var module = Module();
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.Multiple(() => {
      foreach (var (function, arguments, expected) in _calls)
        Assert.That(IrInterpreter.Call(module, function, arguments), Is.EqualTo(expected), $"{function}({string.Join(", ", arguments)})");
    });
  }

  [Test]
  [Category("EndToEnd")]
  public void EveryFill_RunsAsDotNet() {
    static string Call((string Function, object[] Arguments, object Expected) call)
      => $"WScript.Echo test_fmt({call.Function}({string.Join(", ", call.Arguments.Select(argument => Convert.ToString(argument, CultureInfo.InvariantCulture)))}))";
    var lines = RunLines(LegalizedEmit(Module()), string.Join('\n', _calls.Select(Call)));
    Assert.That(lines, Is.EqualTo(_calls.Select(call => FormatExpected(call.Expected))));
  }

  [Test]
  public void AFillOnTheSpot_NeedsNoViewAndNoCopyOfAVariable() {
    var script = Emit(ImportCSharpRaw("using System; public static class T { public static int F() { var a = new int[3]; a.AsSpan().Fill(7); return a[0]; } }"));
    Assert.That(script, Does.Contain("Call ply_arr_fill_part(a, 0, Null, 7)").And.Not.Contain("ply_Buf"));
  }

  [Test]
  public void AViewThatIsKept_KeepsItsBuffer() {
    var script = Emit(ImportCSharpRaw("using System; public static class T { public static int F() { var a = new int[3]; var s = a.AsSpan(); s.Fill(7); return a[0]; } }"));
    Assert.That(script, Does.Contain("ply_buf_wrap(").And.Contain(".FillAll(7)").And.Not.Contain("ply_arr_fill_part"));
  }

  /// <summary>A null array has an empty view: filling it whole does nothing, a part of it does not exist.</summary>
  private static IrModule OfNoArray(params IrExpr[] part) {
    var ints = IrType.Array(IrType.I32);
    var array = L("a", ints);
    var view = new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.I32), [R(array), .. part]);
    return new("M", [Function("F", IrType.I32, [array], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [view, I(1)])), new IrReturn(I(5)))]);
  }

  [Test]
  [Category("EndToEnd")]
  public void AFillOfNoArray_DoesNothingOrRaises() {
    Assert.That(RunLines(Emit(OfNoArray()), "WScript.Echo F(Null)"), Is.EqualTo(new[] { "5" }));
    Assert.That(RunLines(Emit(OfNoArray(I(1))), "On Error Resume Next\nWScript.Echo F(Null)\nWScript.Echo Err.Source"), Is.EqualTo(new[] { "ArgumentOutOfRangeException" }));
  }

  [Test]
  [Category("EndToEnd")]
  public void AFillThroughTheUnwrapOfAnOptional_ReachesTheVariable() {
    var ints = IrType.Array(IrType.I32);
    var held = L("o", IrType.Optional(ints));
    var module = new IrModule("M", [Function("F", IrType.I32, [],
      new IrDeclare(held, new IrSome(new IrNewArray(ints, I(2)))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [new IrUnwrap(R(held)), I(6)])),
      new IrReturn(new IrArrayLoad(new IrUnwrap(R(held)), I(1))))]);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(6));
    Assert.That(RunLines(Emit(module), "WScript.Echo F()"), Is.EqualTo(new[] { "6" }));
  }

}
