using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Local functions that take or return a span or take a parameter by reference (#3101): what the imported
/// module computes against the C# compiler's build of the same source, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class CSharpLiftedFunctionTests {

  private static string Source(string members) => $$"""
    #nullable disable
    using System;
    public delegate int Reader(ReadOnlySpan<int> x); public delegate Span<int> Cutter(int n); public delegate int Op(int x);
    public static class Snippet {
      public const int Two = 2;
      {{members}}
    }
    """;

  /// <summary>Holds the result of <c>F</c>, also where it traps, against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string members, params int[] arguments) {
    var source = Source(members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in arguments.DefaultIfEmpty(3)) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: spans and parameters by reference, read and written, given and returned.</summary>
  [TestCase("public static int F(int n) { var a = new int[] { n, 2 }; return Sum(a); static int Sum(ReadOnlySpan<int> x) => x[0] + x.Length; }", TestName = "a read-only span")]
  [TestCase("public static int F(int n) { var a = new int[4]; Put(a, 1, n); Put(a.AsSpan(1), 1, n + 1); return a[1] * 100 + a[2]; void Put(Span<int> x, int at, int v) { x[at] += v; } }", TestName = "a span that is written")]
  [TestCase("public static int F(int n) { var a = new int[] { 1, 2, 3, 4, n }; return Rest(a, 2)[2] + Rest(a, 1).Length; static ReadOnlySpan<int> Rest(ReadOnlySpan<int> x, int by) => x[by..]; }", TestName = "a span as the result")]
  [TestCase("public static int F(int n) { var p = n; var r = Next(ref p) * 10 + Next(ref p); return r * 100 + p; static int Next(ref int at) => at++; }", TestName = "ref")]
  [TestCase("public static int F(int n) { if (!Try(n, out var half)) return -1; return half; static bool Try(int x, out int h) { h = x / 2; return x % 2 == 0; } }", TestName = "out")]
  [TestCase("public static int F(int n) { var p = n; return Twice(in p) + Twice(4); static int Twice(in int x) => x * 2; }", TestName = "in")]
  [TestCase("public static int F(int n) { var a = new int[] { 7, 8, 9 }; var p = 0; int s = 0; while (p < n) s = s * 10 + Read(a, ref p); return s; static int Read(ReadOnlySpan<int> d, ref int at) { return d[at++]; } }", TestName = "a span and ref")]
  public void Signature_IsTakenOver(string members) => AgreesWithDotNet(members, 0, 1, 2, 3, 4);

  /// <summary>Test design 2: defaults, named arguments, and each place a local function may be declared and called.</summary>
  [TestCase("public static int F(int n) { var a = new int[] { n, 5, 6 }; return At(a) * 100 + At(at: 2, x: a) * 10 + At(a, 1); static int At(ReadOnlySpan<int> x, int at = 0) => x[at]; }", TestName = "a default and names")]
  [TestCase("static int Less(int a, int b) => a - b; public static int F(int n) { var p = n; Up(ref p); return p; static void Up(ref int x) => x = Less(b: 2, a: x); }", TestName = "names of a method it calls")]
  [TestCase("public static int F(int n) { var s = 0; for (var i = 0; i < n; ++i) { Add(ref s, i); continue; static void Add(ref int t, int v) => t += v; } return s; }", TestName = "in a loop")]
  [TestCase("public static int F(int n) { Func<int, int> f = x => { var y = x; Up(ref y); return y; static void Up(ref int v) => v += 5; }; return f(n); }", TestName = "in a lambda")]
  [TestCase("public static int F(int n) { var s = n; Func<int> f = () => { var y = 1; Up(ref y); return y + s; }; return f(); static void Up(ref int v) => v += 5; }", TestName = "called by a lambda")]
  [TestCase("public static int F(int n) { var s = n; return G(); int G() { var y = s; Up(ref y); return y; } static void Up(ref int v) => v += 5; }", TestName = "called by a closure")]
  [TestCase("public static int F(int n) { var a = new int[] { n, 1, 2 }; return Sum(a); static int Sum(ReadOnlySpan<int> x) => x.IsEmpty ? 0 : x[0] + Sum(x[1..]); }", TestName = "recursive")]
  [TestCase("public static int F(int n) { var p = n; Even(ref p); return p; static void Even(ref int x) { if (x > 0) { x -= 2; Odd(ref x); } } static void Odd(ref int x) { if (x > 0) { x -= 3; Even(ref x); } } }", TestName = "mutually recursive")]
  [TestCase("public static int F(int n) { var p = n; Out(ref p); return p; static void Out(ref int x) { In(ref x); x *= 2; static void In(ref int y) => y += 3; } }", TestName = "one in another")]
  [TestCase("public static int F(int n) { var p = n; Out(ref p); return p; static void Out(ref int x) { var k = 4; x += In(1); int In(int y) => y + k; } }", TestName = "a closure in one")]
  [TestCase("static int _s; public static int F(int n) { const int k = 3; var p = n; Up(ref p); return p; static void Up(ref int x) { _s = x; x += k * Two + _s + nameof(n).Length; } }", TestName = "constants and statics")]
  [TestCase("public static int F(int n) { var a = 1; Up(ref a); return a + G(n) + G(n, 2); static void Up(ref int x) => x += 1; } static int G(int n) { var a = n; Up(ref a); return a; static void Up(ref int x) => x += 10; } static int G(int n, int m) { var a = n; Up(ref a); return a; static void Up(ref int x) => x += 100; }", TestName = "one name in several methods")]
  [TestCase("sealed class Box { public int V { get; set; } public int Get(int n) { var y = n; Up(ref y); return y + V; static void Up(ref int x) { var b = new Box { V = 7 }; x += b.V; } } public Box() { var y = 0; Up(ref y); V = y; static void Up(ref int x) => x += 9; } } public static int F(int n) => new Box().Get(n);", TestName = "in the members of a class")]
  public void Place_IsTakenOver(string members) => AgreesWithDotNet(members, 0, 1, 2, 5);

  /// <summary>Test design 2: names that are the member of another object or of a new one, not of <c>this</c>.</summary>
  [Test]
  public void MemberOfAnotherObject_IsNoUseOfThis()
    => AgreesWithDotNet("sealed class Box { public int V; public int Get(int n) { Up(ref n, this); return n; static void Up(ref int x, Box b) { var c = new Box { V = 2 }; x += b.V + c.V + nameof(V).Length; } } } public static int F(int n) { var b = new Box(); b.V = n; return b.Get(n); }", 1, 4);

  /// <summary>Test design 3: a plain local function that one with such a signature calls is a function of the module as well, also as a value.</summary>
  [TestCase("public static int F(int n) { var p = n; Up(ref p); return p + Plus(1); static int Plus(int x) => x + 3; static void Up(ref int x) => x = Plus(x); }", 0)]
  [TestCase("public static int F(int n) { var p = n; Up(ref p); Op f = Plus; return p + f(1); static int Plus(int x) => More(x) + 3; static int More(int x) => x * 2; static void Up(ref int x) => x = Plus(x); }", 1)]
  [TestCase("public static int F(int n) { var p = n; Up(ref p); return p + Alone(2); static int Alone(int x) => x + 3; static void Up(ref int x) => ++x; }", 1)]
  [TestCase("public static int F(int n) { return Even(n); static int Even(int x) => x <= 0 ? 1 : Odd(x - 1); static int Odd(int x) => x <= 0 ? 0 : Even(x - 1); }", 3)]
  public void CalledFunction_IsLiftedToo(string members, int invokes) {
    var module = AgreesWithDotNet(members, 0, 4);
    Assert.That(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrInvoke>().Count(), Is.EqualTo(invokes));
  }

  /// <summary>Test design 4: index outside the span, and a trap after the reference was written.</summary>
  [TestCase("public static int F(int n) { var a = new int[] { 1, 2, 3 }; return At(a, n); static int At(ReadOnlySpan<int> x, int at) => x[at]; }")]
  [TestCase("public static int F(int n) { var p = 0; try { Set(ref p, n); } catch (DivideByZeroException) { p += 100; } return p; static void Set(ref int x, int by) { x = 5; x /= by; } }")]
  public void Trap_IsKept(string members) => AgreesWithDotNet(members, -1, 0, 2, 3);

  /// <summary>Test design 5: C# output has the local function again, and calls the function of the module where another needs it.</summary>
  [Test]
  public void CSharpOutput_HasTheLocalFunctionAgain() {
    const string members = "public static int F(int n) { var a = new int[] { n, 2 }; return Sum(a); static int Sum(ReadOnlySpan<int> x) { var s = 0; foreach (var v in x) s += v; return s; } }";
    var module = AgreesWithDotNet(members);
    Assert.That(module.ScopeFunctions, Is.EqualTo(new[] { new IrScopeFunction("F", "F_Sum", IrCaptureClass.Static, true) }));
    var text = CSharpEmitter.Emit(module).Single(file => file.Path.EndsWith(".cs", System.StringComparison.Ordinal)).Content;
    Assert.That(text, Does.Contain("    static int F_Sum(global::System.ReadOnlySpan<int> x)"));
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(new PrototypeCall("F", [5])), Is.EqualTo(GeneratedCSharp.Compile(Source(members), false).Outcome(new PrototypeCall("F", [5]))));
  }

  /// <summary>A function used as a value is not noted as one of a scope, which is only ever called.</summary>
  [Test]
  public void FunctionUsedAsAValue_IsNoScopeFunction() {
    var module = AgreesWithDotNet("public static int F(int n) { var p = n; Up(ref p); Op f = Plus; return p + f(1); static int Plus(int x) => x + 3; static void Up(ref int x) => x = Plus(x); }");
    Assert.That(module.ScopeFunctions.Select(function => function.Name), Is.EqualTo(new[] { "F_Up" }));
  }

  /// <summary>Test design 6: what is refused, by name.</summary>
  [TestCase("public static int F(int n) { var a = new int[] { 1 }; return G(a); int G(ReadOnlySpan<int> x) => x[0] + n; }", "a local function with a span or a ref parameter that uses 'n' of the function around it")]
  [TestCase("public static int F(int n) { var k = 1; G(ref n); return n; void G(ref int x) { Func<int> f = () => k; x = f(); } }", "a local function with a span or a ref parameter that uses 'k' of the function around it")]
  [TestCase("public static int F(int n) { var k = 1; G(ref n); return n; int H() => k; void G(ref int x) => x = H(); }", "a local function with a span or a ref parameter that uses 'k' of the function around it")]
  [TestCase("sealed class Box { int _v; public int Get(int n) { G(ref n); return n; void G(ref int x) => x = _v; } } public static int F(int n) => new Box().Get(n);", "a local function with a span or a ref parameter that uses 'this' of the function around it")]
  [TestCase("sealed class Box { int _v; public int Get(int n) { G(ref n); return n; void G(ref int x) => x = this._v; } } public static int F(int n) => new Box().Get(n);", "a local function with a span or a ref parameter that uses 'this' of the function around it")]
  [TestCase("sealed class Box { int V() => 1; public int Get(int n) { G(ref n); return n; void G(ref int x) => x = V(); } } public static int F(int n) => new Box().Get(n);", "a local function with a span or a ref parameter that uses 'this' of the function around it")]
  [TestCase("static T G<T>(T v) { var n = 0; H(ref n); return v; static void H(ref int x) => ++x; } public static int F(int n) => G(n);", "a local function with a span or a ref parameter in something generic")]
  [TestCase("public static int F(int n) { G(1, 2); return n; static void G(params ReadOnlySpan<int> x) { } }", "params")]
  [TestCase("public static int F(int n) { G(ref n); return n; static void G(ref int x) { again: x = 1; goto again; } }", "a goto backwards or into another section")]
  [TestCase("public static int F(int n) { Reader f = x => x.Length; return f(new int[n]); }", "a delegate that takes or returns a span")]
  [TestCase("public static int F(int n) { Cutter f = x => new int[x]; return f(n).Length; }", "a delegate that takes or returns a span")]
  public void Refused_IsNamed(string members, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains($"'{named}' is not supported yet"), string.Join("\n", result.Diagnostics));
  }

}
