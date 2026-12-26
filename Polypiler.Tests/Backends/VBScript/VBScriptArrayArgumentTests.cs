using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// An array passed to a function that changes it (#3468) or gives its parameter another one (#3469). The
/// expected values are .NET's.
/// </summary>
[TestFixture]
public sealed class VBScriptArrayArgumentTests {

  private const string Source = """
    using System;
    public sealed class K { public int N; public K(int[] a) { a[0] = 7; N = 1; } public int Put(int[] a) { a[1] = 8; return 5; } public void Clear(int[] a) { a[0] = 0; } }
    public static class T {
      static int _calls;
      static int Next() { _calls = _calls + 1; return _calls; }
      static int Counted(int[] a) { a[0] = 7; _calls = _calls + 10; return _calls; }
      static int Three(int x, int y, int z) { return x * 10000 + y * 100 + z; }
      static void Set(int[] a) { a[0] = 7; }
      static int SetGive(int[] a) { a[0] = 7; return a[1]; }
      static int Two(int[] a, int[] b) { a[0] = 7; return b[0]; }
      static int[] Same(int[] a) { a[0] = 7; return a; }
      static void SetRaise(int[] a) { a[0] = 7; throw new InvalidOperationException("x"); }
      static void Swap(int[] a) { a = new int[] { 9, 9 }; a[0] = 6; }
      static int Use(Func<int> f) { return f() + f(); }
      static int Cap(int[] a) { Func<int> f = () => a[1]; a[0] = 7; a[1] = f() + 1; return Use(f); }
      static int CapRead(int[] a) { if (a.Length == 2) a = new int[] { 3, 4, 5 }; Func<int> f = () => a[1]; return Use(f); }
      static int View(int[] a) { var s = a.AsSpan(); s[0] = 7; a = new int[] { 3, 4 }; var t = a.AsSpan(); t[0] = 5; return s[0] * 10 + t[0]; }
      static int Last(int[] a) { a[0] = 7; if (a.Length == 2) { a = new int[] { 3, 4, 5 }; a[1] = 6; } return a[1]; }
      static int Max(int[] a) { if (a.Length == 2) a = new int[] { 3, 4, 5 }; return a[2]; }
      public static int ViewedVoid() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); Set(a); return s[0] * 10 + a[0]; }
      public static int ViewedValue() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); var r = SetGive(a) * 100 + a[0]; return r + s[0] * 10; }
      public static int ViewedTwice() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); return Two(a, a) * 10 + s[0]; }
      public static int ViewedCtor() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); var k = new K(a); return s[0] * 10 + k.N; }
      public static int ViewedMethod() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); var k = new K(new int[1]); k.Clear(a); var r = k.Put(a); return s[1] * 10 + r + s[0]; }
      public static int ViewedRaise() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); try { SetRaise(a); } catch (InvalidOperationException) { return s[0]; } return 0; }
      public static int ViewedAmongOthers() { _calls = 0; var a = new int[] { 1, 2 }; var s = a.AsSpan(); return Three(Next(), Counted(a), Next()) + s[0] * 100000; }
      public static int ViewedShared() { var a = new int[] { 1, 2 }; var b = new int[] { 1, 2 }; var s = a.AsSpan(); var c = Same(b); c[1] = 5; Set(a); return b[1] * 10 + s[0]; }
      public static int Captured() { var a = new int[] { 1, 2 }; Func<int> f = () => a[0]; Set(a); return f(); }
      public static int Invoked() { var a = new int[] { 1, 2 }; Action<int[]> f = x => x[0] = 7; f(a); return a[0]; }
      public static int InvokedValue() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); Func<int[], int> f = x => { x[0] = 7; return x[1]; }; var r = f(a); return s[0] * 10 + r; }
      public static int InvokedReplaced() { var a = new int[] { 1, 2 }; Func<int[], int> f = x => { x = new int[] { 8, 9 }; return x[1]; }; var r = f(a); return a[0] * 10 + r; }
      public static int ViewedInvoked() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); Action<int[]> f = x => x[0] = 7; f(a); return s[0]; }
      public static int CapturedInvoked() { var a = new int[] { 1, 2 }; Func<int[], int> f = x => { Func<int> g = () => x[1]; x[1] = 6; return g(); }; var r = f(a); return a[1] * 10 + r; }
      public static int Swapped() { var a = new int[] { 1, 2 }; Swap(a); return a[0]; }
      public static int ViewedSwapped() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); Swap(a); return s[0]; }
      public static int CapturedParameter() { var a = new int[] { 1, 2 }; var r = Cap(a); return r * 100 + a[0] * 10 + a[1]; }
      public static int CapturedReplaced() { var a = new int[] { 1, 2 }; var r = CapRead(a); return r * 100 + a[0] * 10 + a[1]; }
      public static int ViewedParameter() { var a = new int[] { 1, 2 }; var r = View(a); return r * 100 + a[0] * 10 + a[1]; }
      public static int ChangedAndReplaced() { var a = new int[] { 1, 2 }; var r = Last(a); return r * 100 + a[0] * 10 + a[1]; }
      public static int ReadAndReplaced() { var a = new int[] { 1, 2 }; var r = Max(a); return r * 100 + a.Length * 10 + a[1]; }
    }
    """;

  private static readonly (string Function, int Value)[] _values = [
    ("ViewedVoid", 77), ("ViewedValue", 277), ("ViewedTwice", 77), ("ViewedCtor", 71), ("ViewedMethod", 85), ("ViewedRaise", 7),
    ("ViewedAmongOthers", 711112), ("ViewedShared", 57), ("Captured", 7), ("Invoked", 7), ("InvokedValue", 72), ("InvokedReplaced", 19), ("ViewedInvoked", 7), ("CapturedInvoked", 66),
    ("Swapped", 1), ("ViewedSwapped", 1), ("CapturedParameter", 673), ("CapturedReplaced", 812), ("ViewedParameter", 7572), ("ChangedAndReplaced", 672), ("ReadAndReplaced", 522)
  ];

  [Test]
  public void TheInterpreter_GivesTheValuesOfNet() {
    var module = ImportCSharpRaw(Source);
    Assert.That(_values.Select(row => (row.Function, IrInterpreter.Call(module, row.Function, []))), Is.EqualTo(_values.Select(row => (row.Function, (object?)row.Value))));
  }

  [Test, Category("EndToEnd")]
  public void AnArrayAFunctionChanges_IsTheCallers() {
    var driver = string.Join('\n', _values.Select(row => $"WScript.Echo \"{row.Function} \" & {row.Function}()"));
    Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(Source)), driver), Is.EqualTo(_values.Select(row => $"{row.Function} {row.Value}")));
  }

  [Test]
  public void AnArrayAFunctionOnlyReads_IsNotWrittenBack() {
    var script = LegalizedEmit(ImportCSharpRaw("using System; public static class T { static int Read(int[] a) { return a[0]; } public static int F() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); s[0] = 3; return Read(a); } }"));
    Assert.That(script, Does.Contain("F = Read(a.Data)").And.Not.Contain("a.Data = "));
  }

  /// <summary>A parameter a closure captures has no form that changes the caller's array and is then given another: refused, never wrong.</summary>
  [TestCase("static int G(int[] a) { Func<int> f = () => a[0]; a[0] = 7; a = new int[] { 3 }; return f(); } public static int F() { return G(new int[] { 1 }); }")]
  [TestCase("public static int F() { Func<int[], int> f = a => { a[0] = 7; a = new int[] { 3 }; return a[0]; }; return f(new int[] { 1 }); }")]
  public void AParameterOfItsOwnForm_ChangedAndReplaced_IsRefused(string methods)
    => Assert.That(VBScriptEmitter.Check(ImportCSharpRaw($"using System; public static class T {{ {methods} }}")).Select(problem => problem.ToString()),
      Has.Some.Contains("PLY2650").And.Contains("the parameter a, changed and given another array"));

}
