using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// A part of an array copied through a view made on the spot (#3438): <c>a.AsSpan(s, n).ToArray()</c>,
/// which <c>a.slice(...)</c> and <c>[...a]</c> of JavaScript become, copies from the array itself. The
/// array gets no buffer, and its place may be shared.
/// </summary>
[TestFixture]
public sealed class VBScriptArrayPartTests {

  private const string Source = """
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] Items = new int[] { 1, 2, 3, 4 }; }
    public static class T {
      static int _calls;
      static int[] _shared = new int[] { 5, 6 };
      static int Count(int value) { _calls = _calls * 10 + value; return value; }
      static int Sum(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) s = s * 10 + a[i]; return s; }
      static int[] Changed(int[] a) { a[0] = 9; return a; }
      static int[] Copied(int[] a) { return a.AsSpan(1).ToArray(); }
      public static int Whole() { var a = new int[] { 1, 2, 3 }; var b = a.AsSpan().ToArray(); b[0] = 9; return Sum(a) * 1000 + Sum(b); }
      public static int Rest() { var a = new int[] { 1, 2, 3 }; var b = a.AsSpan(1).ToArray(); b[0] = 9; return Sum(a) * 1000 + Sum(b); }
      public static int Part() { var a = new int[] { 1, 2, 3, 4 }; var b = a.AsSpan(1, 2).ToArray(); b[1] = 9; return Sum(a) * 1000 + Sum(b); }
      public static int Passed() { var a = new int[] { 1, 2 }; var b = Changed(a.AsSpan().ToArray()); return Sum(a) * 100 + Sum(b); }
      public static int Field() { var h = new Box(); var b = h.Items.AsSpan(2).ToArray(); b[0] = 9; return Sum(h.Items) * 100 + Sum(b); }
      public static int NoElements() { return new int[0].AsSpan().ToArray().Length; }
      public static int OfGlobal() { var b = _shared.AsSpan(0, 1).ToArray(); b[0] = 1; return Sum(_shared) * 10 + Sum(b); }
      public static int Parameter() { return Sum(Copied(new int[] { 1, 2, 3 })); }
      public static int Aliased() { var a = new int[] { 1, 2 }; var c = a; c[0] = 7; var b = c.AsSpan().ToArray(); b[1] = 9; return Sum(a) * 100 + Sum(b); }
      public static int FieldShared() { var h = new Box(); var c = h.Items; c[0] = 7; var b = h.Items.AsSpan(0, 2).ToArray(); b[1] = 9; return Sum(h.Items) * 100 + Sum(b); }
      public static int OfList() { var l = new List<int[]>(); l.Add(new int[] { 1, 2 }); var b = l[0].AsSpan(1).ToArray(); b[0] = 9; return Sum(l[0]) * 10 + Sum(b); }
      public static int Effects() { _calls = 0; var a = new int[] { 1, 2, 3, 4 }; var b = a.AsSpan(Count(1), Count(2)).ToArray(); return Sum(b) * 100 + _calls; }
      public static double Doubles() { var a = new double[] { 0.5, 1.5 }; return a.AsSpan(1).ToArray()[0]; }
      public static int Outside(int start, int count) { var a = new int[] { 1, 2, 3, 4 }; try { return Sum(a.AsSpan(start, count).ToArray()); } catch (ArgumentOutOfRangeException) { return -1; } }
      public static int OutsideRest(int start) { var a = new int[] { 1, 2, 3, 4 }; try { return Sum(a.AsSpan(start).ToArray()); } catch (ArgumentOutOfRangeException) { return -1; } }
    }
    """;

  /// <summary>The calls, with what .NET gives.</summary>
  private static readonly (string Function, object[] Arguments, object Expected)[] _calls = [
    ("Whole", [], 123923), ("Rest", [], 123093), ("Part", [], 1234029), ("Passed", [], 1292), ("Field", [], 123494),
    ("NoElements", [], 0), ("OfGlobal", [], 561), ("Parameter", [], 23), ("Aliased", [], 7279), ("FieldShared", [], 723479), ("OfList", [], 129),
    ("Effects", [], 2312), ("Doubles", [], 1.5),
    ("Outside", [0, 4], 1234), ("Outside", [0, 3], 123), ("Outside", [4, 0], 0), ("Outside", [2, 0], 0), ("Outside", [3, 1], 4), ("Outside", [3, 2], -1), ("Outside", [0, 5], -1),
    ("Outside", [5, 0], -1), ("Outside", [-1, 1], -1), ("Outside", [1, -1], -1), ("OutsideRest", [4], 0), ("OutsideRest", [5], -1), ("OutsideRest", [-1], -1)
  ];

  [Test]
  public void EveryCopyOfAPart_IsWrittenAndComputesWhatDotNetDoes() {
    var module = ImportCSharpRaw(Source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    foreach (var (function, arguments, expected) in _calls)
      Assert.That(IrInterpreter.Call(module, function, arguments), Is.EqualTo(expected), $"{function}({string.Join(", ", arguments)})");
  }

  [Test]
  [Category("EndToEnd")]
  public void EveryCopyOfAPart_RunsAsDotNetDoes() {
    var driver = string.Join('\n', _calls.Select(call => $"WScript.Echo test_fmt({call.Function}({string.Join(", ", call.Arguments)}))"));
    Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(Source)), driver), Is.EqualTo(_calls.Select(call => FormatExpected(call.Expected))));
  }

  /// <summary>A <c>null</c> array has no elements, as .NET's view of one: the IR traps there, which .NET does not.</summary>
  [Test]
  [Category("EndToEnd")]
  public void ACopyOfNoArray_IsEmpty() {
    const string source = "using System; public sealed class Box { public int[] Items; } public static class T { public static int F() { return new Box().Items.AsSpan().ToArray().Length; } }";
    Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(source)), "WScript.Echo F()"), Is.EqualTo(new[] { "0" }));
  }

  /// <summary>The copy needs no view: the operands stand in the call, and the array of a local stays a VBScript array.</summary>
  [TestCase("a.AsSpan().ToArray()", "ply_arr_part(a, 0, Null)")]
  [TestCase("a.AsSpan(1).ToArray()", "ply_arr_part(a, 1, Null)")]
  [TestCase("a.AsSpan(1, n).ToArray()", "ply_arr_part(a, 1, n)")]
  public void ACopyOfAPart_MakesNoView(string copy, string written) {
    var script = Emit(ImportCSharpRaw($"using System; public static class T {{ public static int F(int n) {{ var a = new int[4]; a[1] = n; var b = {copy}; b[0] = 1; return a[1]; }} }}"));
    Assert.That(script, Does.Contain(written).And.Not.Contain("ply_span").And.Not.Contain("ply_buf"));
  }

}
