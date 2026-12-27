using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// Arrays a function value is given or gives back (#3606). Each array parameter and an array result of a
/// function type is one place of the class analysis (#1785), joined with those of every lambda, function
/// reference and bound method of the type. The values are those .NET 10 gives; the interpreter and
/// cscript have to give them too.
/// </summary>
[TestFixture]
public sealed class VBScriptFunctionValueArrayTests {

  private const string Box = "public sealed class Box { public int[] Items = new int[2]; } ";

  /// <summary>Programs whose array has to be one under all its names, and what <c>T.F()</c> returns.</summary>
  private static readonly object[] _shared = [
    new object[] { "field", Box + "public static class T { public static int F() { var box = new Box(); System.Action<int[]> w = p => { p[0] = 7; }; w(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "aliased variable", "public static class T { public static int F() { var a = new int[2]; var b = a; System.Action<int[]> w = p => { p[0] = 7; }; w(b); return a[0]; } }", 7 },
    new object[] { "global with an alias", "public static class T { static int[] _g = new int[2]; public static int F() { var b = _g; System.Action<int[]> w = p => { p[0] = 7; }; w(_g); return b[0]; } }", 7 },
    new object[] { "element of a list", "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); System.Action<int[]> w = p => { p[0] = 7; }; w(l[0]); return l[0][0]; } }", 7 },
    new object[] { "conditional", "public static class T { static int G(bool c) { var a = new int[2]; var b = new int[2]; System.Action<int[]> w = p => { p[0] = 7; }; w(c ? a : b); return a[0] * 10 + b[0]; } public static int F() { return G(true) * 100 + G(false); } }", 7007 },
    new object[] { "second parameter", Box + "public static class T { public static int F() { var box = new Box(); System.Func<int, int[], int> w = (n, p) => { p[1] = n; return p.Length; }; return w(5, box.Items) * 10 + box.Items[1]; } }", 25 },
    new object[] { "callback of a method", "public sealed class Hash { private readonly int[] _held = new int[4]; private readonly System.Action<int[]> _block; public int Sum; public Hash() { this._block = b => { this.Sum += b[0]; b[0] = 1; }; } public void Feed(int x) { this._held[0] += x; this._block(this._held); } } public static class T { public static int F() { var h = new Hash(); h.Feed(3); h.Feed(4); return h.Sum; } }", 8 },
    new object[] { "function reference", Box + "public static class T { static void W(int[] p) { p[0] = 7; } public static int F() { var box = new Box(); System.Action<int[]> w = W; w(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "function reference and a direct call", Box + "public static class T { static int W(int[] p) { p[0] += 7; return p.Length; } public static int F() { var box = new Box(); System.Func<int[], int> w = W; var a = new int[3]; return w(box.Items) + W(a) + box.Items[0] + a[0]; } }", 19 },
    new object[] { "bound method", Box + "public sealed class M { public int N = 7; public void W(int[] p) { p[0] = this.N; } } public static class T { public static int F() { var box = new Box(); var m = new M(); System.Action<int[]> w = m.W; w(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "bound override", Box + "public abstract class A { public abstract int[] W(int[] p); } public sealed class B : A { public override int[] W(int[] p) { p[0] = 7; return p; } } public sealed class C : A { public override int[] W(int[] p) { return new int[1]; } } public static class T { static A Pick(bool b) { if (b) return new B(); return new C(); } public static int F() { var box = new Box(); System.Func<int[], int[]> w = Pick(true).W; System.Func<int[], int[]> v = Pick(false).W; w(box.Items)[1] = 5; v(box.Items)[0] = 9; return box.Items[0] * 10 + box.Items[1]; } }", 75 },
    new object[] { "result that is captured", "public static class T { public static int F() { var a = new int[2]; System.Func<int[]> g = () => a; g()[0] = 7; return a[0]; } }", 7 },
    new object[] { "result that is a field", Box + "public static class T { public static int F() { var box = new Box(); System.Func<int[]> g = () => box.Items; var b = g(); b[0] = 7; return box.Items[0]; } }", 7 },
    new object[] { "result that is the parameter", "public static class T { public static int F() { var a = new int[2]; System.Func<int[], int[]> g = p => p; g(a)[0] = 7; g(g(a))[1]++; return a[0] + a[1]; } }", 8 },
    new object[] { "result of a list", "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); System.Func<int[]> g = () => l[0]; g()[0] = 7; return l[0][0]; } }", 7 },
    new object[] { "own local with an alias returned", "public static class T { public static int F() { System.Func<int[]> g = () => { var x = new int[1]; var y = x; y[0] = 3; return x; }; return g()[0]; } }", 3 },
    new object[] { "parameter with an alias", "public static class T { public static int F() { System.Func<int[], int> g = a => { var b = a; b[0] = 7; return a[0]; }; return g(new int[2]); } }", 7 },
    new object[] { "parameter chosen beside a captured array", "public static class T { static int G(bool c) { var a = new int[2]; var b = a; b[0] = 1; System.Func<int[], int> g = k => { (c ? a : k)[0] = 5; return k[0]; }; return g(new int[1]) * 10 + a[0]; } public static int F() { return G(true) * 100 + G(false); } }", 551 },
    new object[] { "parameter given another array", Box + "public static class T { public static int F() { var box = new Box(); System.Func<int[], int> g = p => { p[0] = 7; p = new int[3]; p[0] = 9; return p.Length; }; return g(box.Items) * 10 + box.Items[0]; } }", 37 },
    new object[] { "variable, parameter given another array", "public static class T { public static int F() { var a = new int[2]; System.Func<int[], int> g = p => { p[0] = 7; p = new int[3]; p[0] = 9; return p.Length; }; return g(a) * 10 + a[0]; } }", 37 },
    new object[] { "parameter with a view", Box + "public static class T { public static int F() { var box = new Box(); System.Action<int[]> w = p => { var s = System.MemoryExtensions.AsSpan(p); s[0] = 7; p[1] = s[0] + 1; }; w(box.Items); return box.Items[0] * 10 + box.Items[1]; } }", 78 },
    new object[] { "parameter a nested closure captures", Box + "public static class T { public static int F() { var box = new Box(); System.Func<int[], System.Action> w = p => () => { p[0]++; }; var g = w(box.Items); g(); box.Items[0] += 5; g(); return box.Items[0]; } }", 7 },
    new object[] { "parameter read as a sequence", "public static class T { public static int F() { System.Func<int[], int> g = a => { System.Collections.Generic.IEnumerable<int> q = a; a[0] = 7; var n = 0; foreach (var x in q) n += x; return n; }; return g(new int[2]); } }", 7 },
    new object[] { "argument a closure captures", "public static class T { public static int F() { var a = new int[2]; System.Func<int[], int> w = p => { p[0] = 7; return a[0]; }; return w(a); } }", 7 },
    new object[] { "argument twice, beside a view", "public static class T { public static int F() { var a = new int[2]; System.Func<int[], int[], int> w = (p, q) => { var s = System.MemoryExtensions.AsSpan(p); s[0] = 7; return q[0]; }; return w(a, a); } }", 7 },
    new object[] { "field changed while the callback reads its parameter", Box + "public static class T { public static int F() { var box = new Box(); System.Func<int[], int> w = p => { box.Items[0] = 7; return p[0]; }; return w(box.Items); } }", 7 },
    new object[] { "function value given on", Box + "public static class T { static void Run(System.Action<int[]> w, int[] p) { w(p); } public static int F() { var box = new Box(); Run(p => { p[0] = 7; }, box.Items); return box.Items[0]; } }", 7 },
    new object[] { "function value that calls itself", Box + "public static class T { public static int F() { var box = new Box(); System.Action<int[], int> w = null; w = (p, n) => { p[0] += n; if (n > 1) w(p, n - 1); }; w(box.Items, 3); return box.Items[0]; } }", 6 },
    new object[] { "callback that raises after its store", Box + "public static class T { public static int F() { var box = new Box(); System.Action<int[]> w = p => { p[0] = 7; throw new System.InvalidOperationException(\"x\"); }; try { w(box.Items); } catch (System.InvalidOperationException) { box.Items[1] = 1; } return box.Items[0] * 10 + box.Items[1]; } }", 71 },
    new object[] { "list of function values", Box + "public static class T { public static int F() { var box = new Box(); var l = new System.Collections.Generic.List<System.Action<int[]>>(); l.Add(p => { p[0] += 3; }); l.Add(p => { p[0] *= 2; }); foreach (var w in l) w(box.Items); return box.Items[0]; } }", 6 },
    new object[] { "local of an iterator, passed to a function", "public static class T { static void Set(int[] p) { var q = p; q[0] = 7; } static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; Set(a); yield return a[0]; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; } }", 7 },
    new object[] { "local of an iterator, captured and passed to a function", "public static class T { static int Set(int[] p) { var q = p; q[0] = 7; return p.Length; } static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; System.Func<int> g = () => a[0]; var n = Set(a); yield return g() * 10 + n; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; } }", 72 },
    new object[] { "local of an iterator, passed to a function value", "public static class T { static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; System.Action<int[]> w = p => { var q = p; q[0] = 7; }; w(a); yield return a[0]; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; } }", 7 },
    new object[] { "local of an iterator, passed twice", "public static class T { static int Set(int[] p, int[] r) { var q = p; q[0] = 7; return r[0]; } static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; System.Func<int[], int[], int> w = Set; yield return w(a, a) * 100; a[0] = 0; yield return Set(a, a) * 10 + a[0]; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; } }", 777 },
    new object[] { "local of an iterator with an alias", "public static class T { static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; var b = a; b[0] = 7; yield return a[0]; b[1] = 3; yield return a[1]; } public static int F() { var n = 0; foreach (var x in S()) n = n * 10 + x; return n; } }", 73 },
    new object[] { "local of an iterator read as a sequence", "public static class T { static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; System.Collections.Generic.IEnumerable<int> q = a; a[0] = 7; foreach (var x in q) yield return x; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; } }", 7 },
    new object[] { "local of an iterator beside a global", "public static class T { static int[] _g = new int[2]; static System.Collections.Generic.IEnumerable<int> S(bool c) { var b = _g; b[0] = 1; var k = new int[1]; (c ? _g : k)[0] = 5; yield return k[0] * 10 + b[0]; } public static int F() { var n = 0; foreach (var x in S(false)) n += x; foreach (var x in S(true)) n += x; return n; } }", 56 },
    new object[] { "local of an iterator a function keeps", Box + "public static class T { static void Keep(Box b, int[] p) { b.Items = p; } static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; var b = new Box(); Keep(b, a); b.Items[0] = 7; yield return a[0]; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; } }", 7 },
    new object[] { "local of an iterator a function value keeps", Box + "public static class T { static System.Collections.Generic.IEnumerable<int> S() { var a = new int[2]; var b = new Box(); System.Action<int[]> k = p => { b.Items = p; }; k(a); b.Items[0] = 7; yield return a[0]; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; } }", 7 },
    new object[] { "element of a sequence a function value keeps", Box + "public static class T { static System.Collections.Generic.IEnumerable<int[]> S() { yield return new int[2]; yield return new int[3]; } public static int F() { var b = new Box(); var n = 0; System.Action<int[]> w = p => { b.Items = p; }; foreach (var x in S()) { w(x); b.Items[0] = 7; n = n * 100 + x[0] * 10 + x.Length; } return n; } }", 7273 },
    new object[] { "loop inside the function value", "public static class T { public static int F() { var a = new int[] { 1, 2, 3 }; var b = a; System.Func<int[], int> w = p => { var n = 0; for (var i = 0; i < p.Length; ++i) { n += p[i]; p[i] = 0; } return n; }; return w(b) * 10 + a[0] + a[2]; } }", 60 }
  ];

  /// <summary>Programs whose arrays stay VBScript arrays, as no run could tell a copy.</summary>
  private static readonly object[] _native = [
    new object[] { "variable changed by the function value", "public static class T { public static int F() { var a = new int[2]; System.Action<int[]> w = p => { p[0] = 7; }; w(a); return a[0]; } }", 7 },
    new object[] { "field nothing changes", "public sealed class Box { public int[] Items = new int[] { 3, 4 }; } public static class T { public static int F() { var box = new Box(); System.Func<int[], int> r = p => p[0] + p[1]; return r(box.Items); } }", 7 },
    new object[] { "own local returned", "public static class T { public static int F() { System.Func<int, int[]> g = n => { var x = new int[n]; x[0] = 7; return x; }; var a = g(2); a[1] = 1; return a[0] + a[1]; } }", 8 },
    new object[] { "own local moved, then returned", "public static class T { public static int F() { System.Func<int, int[]> g = n => { var x = new int[n]; x[0] = 7; var y = x; y[1] = 1; return y; }; return g(2)[0] + g(3)[1]; } }", 8 },
    new object[] { "view that is only read", "public static class T { public static int F() { var a = new int[] { 3, 4 }; System.Func<int[], int> r = p => { System.ReadOnlySpan<int> s = p; return s[0] + s[1]; }; return r(a); } }", 7 },
    new object[] { "array of no elements", "public static class T { public static int F() { System.Func<int[], int> r = p => { for (var i = 0; i < p.Length; ++i) p[i] = 1; return p.Length; }; return r(new int[0]); } }", 0 },
    new object[] { "parameter given another array, unchanged", "public static class T { public static int F() { var a = new int[2]; System.Func<int[], int> g = p => { var n = p.Length; p = new int[3]; return n * 10 + p.Length; }; return g(a) * 10 + a.Length; } }", 232 },
    new object[] { "parameter with a view that is only read, given another array", "public static class T { public static int F() { var a = new int[] { 7, 1 }; System.Func<int[], int> g = p => { System.ReadOnlySpan<int> s = p; p = new int[3]; return s[0] * 10 + p.Length; }; return g(a) * 10 + a[1]; } }", 731 }
  ];

  [TestCaseSource(nameof(_shared))]
  public void AnArrayAFunctionValueChanges_IsShared(string place, string source, int result) {
    var module = ImportCSharpRaw(source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty, place);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result), place);
    Assert.That(Emit(module), Does.Contain("Class ply_Arr"), place);
  }

  [TestCaseSource(nameof(_native))]
  public void AnArrayNoRunCanTellFromACopy_StaysAVBScriptArray(string place, string source, int result) {
    var module = ImportCSharpRaw(source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty, place);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result), place);
    Assert.That(Emit(module), Does.Not.Contain("ply_Arr").And.Not.Contain("ply_share"), place);
  }

  [TestCaseSource(nameof(_shared))]
  [TestCaseSource(nameof(_native))]
  [Category("EndToEnd")]
  public void AnArrayOfAFunctionValue_RunsAsDotNetDoes(string place, string source, int result)
    => Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(source)), "WScript.Echo F()"), Is.EqualTo(new[] { result.ToString(CultureInfo.InvariantCulture) }), place);

  /// <summary>Arrays that reach a function another script gives, and the copy each names.</summary>
  private static readonly object[] _refused = [
    new object[] { Box + "public static class T { public static int F(System.Action<int[]> w) { var box = new Box(); w(box.Items); return box.Items[0]; } }", "the array the field Items passed to a function value" },
    new object[] { "public static class T { public static int F(System.Action<int[]> w) { var a = new int[2]; var b = a; b[0] = 1; w(b); return a[0]; } }", "the shared array b passed to a function value" },
    new object[] { "public static class T { public static int F(System.Func<int[]> w, bool c) { var a = new int[2]; var b = a; b[0] = 1; (c ? a : w())[0] = 5; return a[0]; } }", "the array the result of a function value changed where a shared array may be" }
  ];

  [TestCaseSource(nameof(_refused))]
  public void AnArrayGivenToAFunctionOfAnotherScript_IsRefusedByName(string source, string copy) {
    var problems = VBScriptEmitter.Check(ImportCSharpRaw(source));
    Assert.That(problems.Select(problem => problem.Code), Has.All.EqualTo(VBScriptEmitter.UnsupportedConstructCode));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains(copy));
  }

  /// <summary>Another script's function changes an array that lives in a buffer: it gets a variable, which is written back after the call (#3468).</summary>
  [TestCase("System.Action<int[]> w", "w(a); return a[0] * 10 + a[1];", "Function Invoke(p)", 73)]
  [TestCase("System.Func<int[], int> w", "return w(a) * 100 + a[0] * 10 + a[1];", "Function Invoke(p) : Invoke = 4", 473)]
  [TestCase("System.Action<int[], int[]> w", "w(a, a); return a[0] * 10 + a[1];", "Function Invoke(p, q)", 73)]
  [Category("EndToEnd")]
  public void AnArrayWithAView_IsWhatAFunctionOfAnotherScriptMakesIt(string parameter, string body, string invoke, int result) {
    var source = $"public static class T {{ public static int F({parameter}) {{ var a = new int[2]; System.MemoryExtensions.AsSpan(a)[1] = 3; {body} }} }}";
    Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(source)), $"Class Other : Public Default {invoke} : p(0) = 7 : End Function : End Class\nWScript.Echo F(New Other)"),
      Is.EqualTo(new[] { result.ToString(CultureInfo.InvariantCulture) }));
  }

  /// <summary>A public function that takes a function of a type the module makes too may be given one that changes its array.</summary>
  [Test]
  public void AFunctionTypeAPublicFunctionTakes_CountsAsChangingItsArrays() {
    const string Members = "static int Apply(System.Func<int[], int> f, Box box) { return f(box.Items); } public static int F() { return Apply(p => p[0], new Box()); } } ";
    Assert.That(Emit(ImportCSharpRaw(Box + "public static class T { " + Members)), Does.Not.Contain("ply_Arr"));
    Assert.That(Emit(ImportCSharpRaw(Box + "public static class T { public " + Members)), Does.Contain("ply_Arr"));
  }

}
