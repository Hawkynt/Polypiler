using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>static readonly</c> fields of a struct type (#4362), which are functions that give the value computed at import: against the
/// C# compiler's build of the same source, how the module holds them, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpStructConstantTests {

  private const string Ratio = """
    public readonly record struct Ratio(int N, int D) {
      public static readonly Ratio One = new(1, 1);
      public static Ratio Two { get; } = One + One;
      public static Ratio Of(string text) { if (text.Length != 3) throw new System.ArgumentException("no"); return new(text[0] - '0', text[2] - '0'); }
      public static Ratio operator +(Ratio a, Ratio b) => new(a.N * b.D + b.N * a.D, a.D * b.D);
      public int Scaled(int n) => n * N / D;
    }
    public enum Kind : byte { None, Some = 200 }
    public struct Mixed { public bool B; public Kind K; public char C; public float F; public double G; public ulong U; public sbyte S; public Ratio R; }
    """;

  private static string Snippet(string members, string types = "") => $"public static class Snippet {{ {members} }} {Ratio} {types}";

  private static IrModule AgreesWithDotNet(string members, string types, params int[] arguments) {
    var source = Snippet(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in arguments) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: how the value is written.</summary>
  [TestCase("new(3, 4)"), TestCase("new Ratio(3, 4)"), TestCase("Ratio.Of(\"3/4\")"), TestCase("Ratio.One + new Ratio(1, 2)"), TestCase("default"), TestCase("new Ratio { N = 5, D = 6 }"), TestCase("Ratio.Two")]
  public void Value_IsWhatTheInitializerGives(string value) {
    var module = AgreesWithDotNet($"private static readonly Ratio R = {value}; public static int F(int n) => R.N * 100 + R.D * n;", "", 1, 3);
    Assert.That(module.Globals, Is.Empty);
    Assert.That(module.Functions.Single(function => function.Name == "R").Body.Statements.Single(), Is.InstanceOf<IrReturn>().With.Property("Value").InstanceOf<IrStructNew>());
  }

  /// <summary>Test design 1: a field of every kind, at the ends of its type, is computed to a constant.</summary>
  [Test]
  public void Value_OfEveryKindOfField()
    => AgreesWithDotNet("""
      private static readonly Mixed M = Made(true); private static readonly Mixed Zero = default;
      private static Mixed Made(bool b) => new() { B = b, K = Kind.Some, C = '\uffff', F = 0.1f, G = -1e300, U = ulong.MaxValue, S = -128, R = Ratio.One };
      private static double Sum(Mixed m) => (m.B ? 1 : 0) + (int)m.K + m.C + m.F + m.G + m.U + m.S + m.R.N;
      public static double F(int n) => n == 0 ? Sum(M) : n == 1 ? Sum(Zero) : M.F * M.C;
      """, "", 0, 1, 2);

  /// <summary>Test design 2: where the field is, and what reads it.</summary>
  [TestCase("private static Ratio P { get; } = new(3, 4); public static int F(int n) => P.N * n + P.Scaled(n);", "")]
  [TestCase("public static int F(int n) => Ratio.One.D + Ratio.Two.N * n + T.X.D;", "internal static class T { internal static readonly Ratio X = new(7, 9); }")]
  [TestCase("public static int F(int n) => new C().G(n) + C.Q.N;", "public sealed class C { private static readonly Ratio _p = Make(5); public static readonly Ratio Q = new(8, 9); private static Ratio Make(int a) => new(a, 2); public int G(int n) => _p.Scaled(n); }")]
  [TestCase("private static readonly Ratio R = new(3, 4); private static readonly int[] T = [R.N, R.D]; public static int F(int n) => T[n];", "")]
  [TestCase("private static readonly Ratio R = new(3, 4); private static int G(Ratio r, int n) => r.N * n; public static int F(int n) { var a = new[] { R, Ratio.One }; System.Func<int> f = () => R.D; return G(R, n) + a[0].D + f() + (R == a[0] ? 1 : 0); }", "")]
  public void Constant_IsReadAnywhere(string members, string types) => AgreesWithDotNet(members, types, 0, 1);

  /// <summary>Test design 3: a copy that changes leaves the constant, and a variable may have its name.</summary>
  [Test]
  public void Copy_ChangesAlone()
    => AgreesWithDotNet("private static readonly Mixed M = new() { S = 4 }; public static int F(int n) { var m = M; m.S = (sbyte)n; return m.S * 10 + M.S; }", "", 0, 7);

  /// <summary>The functions are public where the fields are.</summary>
  [Test]
  public void Function_IsShownAsTheField() {
    var module = PrototypeFixture.Import("Snippet.cs", Snippet("public static readonly Ratio A = new(1, 2); internal static readonly Ratio B = new(1, 2); public static int F(int n) => n;", "public sealed class C { public static readonly Ratio Q = new(1, 2); private static readonly Ratio P = new(1, 2); public int V; }"));
    Assert.That(module.Functions.Where(function => function.Name is "A" or "B" or "C_Q" or "C_P" or "Ratio_One").Select(function => (function.Name, function.IsPublic)),
      Is.EquivalentTo(new[] { ("A", true), ("B", false), ("C_Q", true), ("C_P", false), ("Ratio_One", true) }));
  }

  /// <summary>A part that may be absent is no constant of the IR: the function computes it as the source does.</summary>
  [Test]
  public void OptionalPart_IsComputedAtTheRead()
    => AgreesWithDotNet("private static readonly O V = new(4, null); public static int F(int n) => (V.A ?? 9) * n + (V.B ?? 7);", "public readonly record struct O(int? A, int? B);", 0, 2);

  /// <summary>Test design 4: what stays refused.</summary>
  [TestCase("private static Ratio R = new(1, 2); public static int F() => R.N;", "", "a static field of the type Ratio")]
  [TestCase("private static Ratio R { get; set; } = new(1, 2); public static int F() => R.N;", "", "a static field of the type Ratio")]
  [TestCase("private static readonly Ratio[] R = [new(1, 2)]; public static int F() => R[0].N;", "", "a static field of the type Ratio[]")]
  [TestCase("private static readonly Ratio R = new(1, 2); static Snippet() { R = new(3, 4); } public static int F() => R.N;", "", "a static field of the type Ratio")]
  [TestCase("private static readonly Ratio R; public static int F() => R.N;", "", "a static field of the type Ratio")]
  [TestCase("private static readonly H R = new(new int[2]); public static int F() => R.A.Length;", "public readonly struct H { public readonly int[] A; public H(int[] a) { A = a; } }", "a static field of the type H")]
  [TestCase("private static int _n = 2; private static readonly Ratio R = new(++_n, 2); public static int F() => R.N;", "", "a static field of the type Ratio whose value depends on a static field")]
  [TestCase("private static readonly int[] _t = Made(); private static int[] Made() => new int[4]; private static readonly Ratio R = new(_t.Length, 2); public static int F() => R.N;", "", "a static field of the type Ratio whose value depends on a static field")]
  public void Refusals_AreNamed(string members, string types, string what)
    => Assert.That(Messages(members, types), Has.Some.EqualTo($"'{what}' is not supported yet"));

  /// <summary>Test design 4: an initializer that has no value, which .NET reports at the first use of the class.</summary>
  [TestCase("Ratio.Of(\"3\")", "no"), TestCase("new((new int[1])[Two()], 1)", "index"), TestCase("Endless()", "steps")]
  public void ValueThatCannotBeComputed_IsRefused(string value, string reason) {
    var messages = Messages($"private static readonly Ratio R = {value}; private static int Two() => 2; private static Ratio Endless() {{ var n = 0; while (Two() == 2) ++n; return new(n, 1); }} public static int F() => R.N;", "");
    Assert.That(messages.Single(), Does.StartWith("'a static field of the type Ratio whose value cannot be computed: ").And.Contains(reason));
  }

  /// <summary>Test design 4: an initializer the frontend cannot read is refused for its own reason, once.</summary>
  [Test]
  public void InitializerThatIsRefused_IsReportedOnce()
    => Assert.That(Messages("private static readonly Ratio R = new(new System.Random(1).Next(), 1); public static int F() => R.N;", ""), Has.One.Contains("Random"));

  private static string[] Messages(string members, string types) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members, types));
    Assert.That(result.Module, Is.Null);
    return [.. result.Diagnostics.Select(diagnostic => diagnostic.Message)];
  }

}
