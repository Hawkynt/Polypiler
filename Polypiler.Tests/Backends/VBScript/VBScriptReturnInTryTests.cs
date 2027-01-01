using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// A <c>return</c> inside a <c>try</c> whose expression raises (#3442): the body runs under
/// <c>On Error Resume Next</c>, so the script leaves the body before it leaves the function.
/// </summary>
[TestFixture]
public sealed class VBScriptReturnInTryTests {

  private const string Source = """
    using System;
    public static class T {
      static int _n;
      static int G(int x) { if (x > 1) throw new InvalidOperationException("x"); return x; }
      static int[] Made(int x) { if (x > 1) throw new InvalidOperationException("x"); return new int[x]; }
      static int[] Kept(int x) { try { return Made(x); } catch (InvalidOperationException) { return new int[3]; } }
      static int InFinally(int x) { _n = 0; try { return G(x); } finally { _n = _n + 7; } }
      static int FromCatch(int x) { _n = 0; try { return G(2); } catch (InvalidOperationException) { return G(x); } finally { _n = _n + 7; } }
      public static int Caught(int x) { try { return G(x); } catch (InvalidOperationException) { return -1; } }
      public static int GoesOn(int x) { _n = 0; try { return G(x); } catch (InvalidOperationException) { _n = 5; } return 9 + _n; }
      public static int CaughtBesideFinally(int x) { _n = 0; try { return G(x); } catch (InvalidOperationException) { _n = 5; } finally { _n = _n + 1; } return 9 + _n; }
      public static int CaughtOutside(int x) { try { return InFinally(x) * 10 + _n; } catch (InvalidOperationException) { return -_n; } }
      public static int ThrownInCatch(int x) { try { return FromCatch(x) * 10 + _n; } catch (InvalidOperationException) { return -_n; } }
      public static int OfArray(int x) { return Kept(x).Length; }
      public static int Element(int x) { var a = new int[] { 4, 5 }; try { return a[x]; } catch (IndexOutOfRangeException) { return -1; } }
      public static int InLoop(int x) { try { for (var i = 0; i < 2; ++i) if (i == 1) return G(x); } catch (InvalidOperationException) { return -1; } return 3; }
    }
    """;

  /// <summary>The functions, with what .NET gives for 1 and for 2.</summary>
  private static readonly (string Function, int One, int Two)[] _calls = [
    ("Caught", 1, -1), ("GoesOn", 1, 14), ("CaughtBesideFinally", 1, 15), ("CaughtOutside", 17, -7), ("ThrownInCatch", 17, -7),
    ("OfArray", 1, 3), ("Element", 5, -1), ("InLoop", 1, -1)
  ];

  [Test]
  public void AReturnThatRaises_ReachesItsCatchInTheIR() {
    var module = ImportCSharpRaw(Source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    foreach (var (function, one, two) in _calls)
      Assert.That((IrInterpreter.Call(module, function, [1]), IrInterpreter.Call(module, function, [2])), Is.EqualTo(((object)one, (object)two)), function);
  }

  [Test]
  [Category("EndToEnd")]
  public void AReturnThatRaises_ReachesItsCatch() {
    var driver = string.Join('\n', _calls.Select(call => $"WScript.Echo \"{call.Function} \" & {call.Function}(1) & \" \" & {call.Function}(2)"));
    Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(Source)), driver), Is.EqualTo(_calls.Select(call => $"{call.Function} {call.One} {call.Two}")));
  }

  [Test]
  public void AReturnOutsideATry_HasNoCheck()
    => Assert.That(Emit(ImportCSharpRaw("public static class T { static int G() { return 1; } public static int F() { return G(); } }")), Does.Not.Contain("Err.Number"));

}
