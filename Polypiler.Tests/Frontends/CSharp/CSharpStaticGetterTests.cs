using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Static properties that compute, which are functions of the module or static methods of their class, and
/// automatic ones that are no constant, which are state (#4360): against the C# compiler's build of the same
/// source, how the module holds them, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpStaticGetterTests {

  private static string Snippet(string members, string types = "") {
    // The build takes no using that nothing needs.
    var code = $"public static class Snippet {{ {members} }} {types}";
    var usings = new[] { ("System", new[] { "Func<", "Span<", "InvalidOperation", "Obsolete" }), ("System.Collections.Generic", ["List<"]) };
    return string.Concat(usings.Where(entry => entry.Item2.Any(code.Contains)).Select(entry => $"using {entry.Item1};\n")) + code;
  }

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

  private static IrModule Import(string members, string types = "") => PrototypeFixture.Import("Snippet.cs", Snippet(members, types));

  private static void IsRefused(string members, string types, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members, types));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.EqualTo(("PLY1002", $"'{what}' is not supported yet")), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Test design 1: every type a getter gives, and every way to write one.</summary>
  [TestCase("static int P => _n * 2;", "P + n"), TestCase("static int P { get => _n + 1; }", "P * n"), TestCase("static int P { get { var a = _n; a *= 3; return a; } }", "P - n")]
  [TestCase("static byte[] P => [1, 2, 3];", "P[1] + P.Length + n"), TestCase("static byte[] P { get; } = [4, 5, 6];", "P[1] + P.Length + n"), TestCase("static string[] P => [\".a\", \".bcd\"];", "P[1].Length + n")]
  [TestCase("static string P => \"x\" + _n;", "P.Length + n"), TestCase("static bool P => _n > 5;", "(P ? n : 0)"), TestCase("static double P => _n / 2.0;", "(int)(P * 4) + n"), TestCase("static ulong P => 1UL << _n;", "(int)(P >> 3) + n")]
  [TestCase("static int? P => 5;", "P.Value + n"), TestCase("static List<int> P => [_n, 2];", "P[0] + P.Count + n"), TestCase("static (int A, int B) P => (_n, 2);", "P.A + P.B * n")]
  [TestCase("static readonly byte[] _t = [7, 8]; static ReadOnlySpan<byte> P => _t;", "P[1] + P.Length + n"), TestCase("static readonly byte[] _t = [7, 8, 9]; static ReadOnlySpan<byte> P => _t.AsSpan(1);", "P[0] + P.Length + n")]
  [TestCase("static ReadOnlySpan<byte> P => \"abc\"u8.Slice(1);", "P[0] + P.Length + n"), TestCase("static int Q => _n + 1; static int P => Q * Q;", "P + n")]
  public void Getter_GivesWhatItComputes(string members, string read)
    => AgreesWithDotNet($"private static int _n = 7; {members} private static int G() => _n; public static int F(int n) => {read} + G();", "", 0, 1, 5);

  /// <summary>Test design 1: structs and objects.</summary>
  [TestCase("static Point P => new(3, 4);", "P.X * 10 + P.Y + n"), TestCase("static Box P => new Box { V = 6 };", "P.V + n"), TestCase("static Point P => new(3, 4);", "Point.Zero.X + Point.One.Y + P.Sum + n")]
  [TestCase("static Point[] P => [new(1, 2), Point.One];", "P[1].X + P[0].Y + n")]
  public void Getter_GivesAStructOrAnObject(string members, string read)
    => AgreesWithDotNet($"{members} public static int F(int n) => {read};", "public readonly struct Point { public readonly int X, Y; public Point(int x, int y) { X = x; Y = y; } public static Point Zero => default; public static Point One => new(1, 1); public int Sum => X + Y; } public sealed class Box { public int V; }", 0, 2);

  /// <summary>Test design 2: a getter runs at every read, where it stands.</summary>
  [TestCase("return Next * 100 + Next * 10 + n;"), TestCase("return Two(Next, Next) + n;"), TestCase("var a = new[] { 1, 2, 3, 4 }; return a[Next] * 10 + a[Next];"), TestCase("var s = 0; while (Next < 5) s += n; return s + Next;")]
  [TestCase("var s = 0; for (var i = Next; i < 3 + Next && i < 40; ++i) s += i; return s;"), TestCase("return n > 1 && Next > 0 ? Next : -Next;"), TestCase("var a = new int[4]; a[Next] = Next; a[Next] += Next; return a[1] * 10 + a[3];")]
  [TestCase("_n = 5; var k = _n + Next + _n; return k;"), TestCase("return Snippet.Next switch { 1 => Next, _ => 7 };"), TestCase("int v = Next, w = v; (v, w) = (Next, v); return v * 10 + w;"), TestCase("return Next is > 0 and < 2 ? 1 : 0;")]
  public void Getter_RunsAtEveryRead(string body)
    => AgreesWithDotNet($"private static int _n; private static int Next => ++_n; private static int Two(int a, int b) => a * 10 + b; private static int Go(int n) {{ {body} }} public static int F(int n) {{ _n = 0; return Go(n); }}", "", 0, 1, 2);

  /// <summary>Test design 2: an array a getter makes is a new one at every read, that of an automatic property the same.</summary>
  [Test]
  public void Arrays_AreNewWhereTheGetterMakesThem()
    => AgreesWithDotNet("static int[] New => [1, 2]; static int[] Same { get; } = [1, 2]; public static int F(int n) { New[0] = 9; Same[0] += n; var a = New; a[1] = 5; return New[0] * 100 + New[1] * 10 + Same[0]; }", "", 2);

  /// <summary>Test design 3: where the property is declared and where it is read.</summary>
  [TestCase("internal static class T { private static int _k = 3; internal static int P => _k++; }", "T.P * 10 + T.P + n")]
  [TestCase("internal static class T { public static int P => U.Q + 1; private static class U { internal static int Q => new int[4].Length; } }", "T.P + n")]
  [TestCase("public sealed class C { private static int _k = 3; private static int Own => _k++; public static int P => Own * 2; public int V => Own + P; }", "C.P * 100 + new C().V + n")]
  [TestCase("public class B { protected static int K => new int[2].Length; } public sealed class C : B { public static int P => K + 1; }", "C.P + n")]
  [TestCase("public sealed class C { public int V; public C(int v) { V = v; } public static C P => new C(1) { V = 4 }; public static C Q { get; } = new C(5); }", "C.P.V * 10 + C.Q.V + n")]
  [TestCase("public sealed class C { private readonly int _p; public C(int p) { _p = p + P; } public static int P => new int[3].Length; public int G(int P) => P + C.P + _p; }", "new C(n).G(7)")]
  [TestCase("public struct S { public int V; public static int P => new int[3].Length; public static int[] Q { get; } = Made(); private static int[] Made() => [5, 6]; }", "S.P + S.Q[1] + n")]
  public void Getter_OfAnotherType(string types, string read) => AgreesWithDotNet($"public static int F(int n) => {read};", types, 1);

  /// <summary>Test design 3: read by an initializer, a lambda, a local function and a sequence.</summary>
  [TestCase("static int P => 2 + 3 * Two(); static int Two() => 2; static readonly int[] T = new int[P]; public static int F(int n) => T.Length + n;")]
  [TestCase("static int[] P => [3, 4]; public static int F(int n) { Func<int, int> f = i => P[i & 1] + n; int G() => P.Length; return f(1) + G() + G() * n; }")]
  [TestCase("static int P { get { int G(int a) => a * 2; return G(4); } } public static int F(int n) => P + n;")]
  public void Getter_ReadByOtherCode(string members) => AgreesWithDotNet(members, "", 0, 1, 3);

  /// <summary>Test design 4: automatic properties are state.</summary>
  [TestCase("static int P { get; set; }", "P += n; ++P; P = P * 2; return P;"), TestCase("static int P { get; set; } = 4;", "P++; return P--;"), TestCase("internal static int P { get; } = G(); static int G() => 6;", "return P + n;")]
  [TestCase("static string P { get; set; } = \"ab\";", "P += \"c\"; return P.Length + n;"), TestCase("static bool P { get; set; }", "P = !P; return P ? n : 0;"), TestCase("static int[] P { get; } = new int[3];", "P[n] = 4; return P[n] + P.Length;")]
  [TestCase("static List<int> P { get; } = [];", "P.Clear(); P.Add(n); P.Add(2); return P.Count * 10 + P[0];"), TestCase("internal static long P { get; private set; } = 1L << 40;", "P >>= 38; var r = (int)P; P = 1L << 40; return r;")]
  public void AutomaticProperty_IsState(string property, string body) {
    var module = AgreesWithDotNet($"{property} public static int F(int n) {{ {body} }}", "", 1);
    Assert.That(module.Globals.Single().Name, Is.EqualTo("P"));
  }

  /// <summary>Test design 4: those of a class are its static fields.</summary>
  [TestCase("private static int P { get; set; }"), TestCase("public static int P { get; private set; }"), TestCase("public static int P { get; set; } = Two(1); private static int Two(int a) => a - 1;")]
  public void AutomaticProperty_OfAClass(string property) {
    var module = AgreesWithDotNet("public static int F(int n) => new C().G(n);", $"public sealed class C {{ {property} public int G(int n) {{ P = n; P += 2; C.P++; return P; }} }}", 0, 3);
    Assert.That(module.Types.OfType<IrClassType>().Single().StaticFields.Single().Name, Is.EqualTo("C.P"));
  }

  /// <summary>Test design 4: a get-only property the static constructor gives a value, behind a constant one too.</summary>
  [TestCase("internal static int P { get; } static Snippet() { P = 6; }"), TestCase("internal static int P { get; } = 5; static Snippet() { P = P + 2; }")]
  public void AutomaticProperty_GivenByTheStaticConstructor(string members) {
    var module = AgreesWithDotNet($"{members} public static int F(int n) => P + n;", "", 0, 2);
    Assert.That(module.Globals.Single().Name, Is.EqualTo("P"));
  }

  /// <summary>Test design 5: a variable of the name of the property, and a getter that traps.</summary>
  [TestCase("static int P => new int[3].Length; public static int F(int n) { var s = Snippet.P; { int P = n; s += P + Snippet.P; } return s; }")]
  [TestCase("static int P => new int[3].Length; public static int F(int P) => P + Snippet.P;")]
  [TestCase("static int _n; static int P => _n == 0 ? throw new InvalidOperationException(\"no\") : _n; public static int F(int n) { _n = n; return P; }")]
  [TestCase("static readonly int[] _t = [1]; static int _n; static int P => _t[_n]; public static int F(int n) { _n = n; return P; }")]
  public void Boundaries(string members) => AgreesWithDotNet(members, "", 0, 1);

  /// <summary>The function a property is has its name and is public where the property is; that of a class is a static method.</summary>
  [Test]
  public void Function_IsNamedAndShownAsTheProperty() {
    var module = Import("public static int[] A => [1]; private static int B => A.Length; public static int F(int n) => B + T.P[0] + U.P + C.Q;",
      "public static class T { public static int[] P => [2]; } internal static class U { public static int P => new int[1].Length; } public sealed class C { public static int Q => new int[1].Length; }");
    Assert.That(module.Functions.Select(function => (function.Name, function.IsPublic)), Is.EquivalentTo(new[] { ("A", true), ("B", false), ("F", true), ("T_P", true), ("U_P", false), ("C.Q", false), ("C.ctor", false) }));
    Assert.That(module.Types.OfType<IrClassType>().Single().Methods.Select(method => (method.Name, method.IsStatic, method.Visibility)), Is.EqualTo(new[] { ("Q", true, IrVisibility.Public) }));
  }

  /// <summary>A public automatic property is shown by a function of its name; the state behind it has a name of its own.</summary>
  [Test]
  public void PublicAutomaticProperty_IsShownByAFunction() {
    var module = AgreesWithDotNet("public static int P { get; } = G(); public static int[] A { get; } = [1, 2]; static int G() => 6; public static int F(int n) => P + n + A[1];", "", 0, 4);
    Assert.That(module.Globals.Select(global => global.Name), Is.EqualTo(new[] { "p", "a" }));
    Assert.That(module.Functions.Where(function => function.IsPublic).Select(function => function.Name), Is.EquivalentTo(new[] { "P", "A", "F" }));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("P", [])).ToString(), Is.EqualTo("6"));
  }

  /// <summary>Test design 6: the forms out of scope.</summary>
  [TestCase("static int _n; static int P { get => _n; set => _n = value; } public static int F() => P;", "", "a static property with a setter of its own")]
  [TestCase("static int _n; static int P { set => _n = value; } public static int F() => 1;", "", "a static property with a setter of its own")]
  [TestCase("public static int F() => 1;", "public sealed class C { static int _n; public static int P { get => _n; set => _n = value; } }", "a static property with a setter of its own")]
  [TestCase("public static int P { get; set; } public static int F() => P;", "", "a public mutable static field P")]
  [TestCase("public static int F() => new C<int>().V;", "public sealed class C<T> { public int V; public static int P => new int[1].Length; }", "a static property of a generic class")]
  [TestCase("static string P { get; set; } public static int F() => 1;", "", "a string field without an initializer, P")]
  [TestCase("static int[] P { get; set; } = [1]; public static int F() { P = [2]; return P[0]; }", "", "an assignment to the array field P")]
  [TestCase("static int P { get; } public static int F() => P;", "", "a static property without a setter or a value")]
  [TestCase("static int _n; static int P => _n; static readonly int[] T = new int[P]; public static int F() => T.Length;", "", "an initializer that calls P, which reads or writes a static field")]
  [TestCase("public static int F() => 1;", "public class B { public static int P => new int[1].Length; } public sealed class C : B { public static int P => new int[2].Length; }", "new member hiding")]
  [TestCase("public static int F() => 1;", "public sealed class C { [Obsolete] public static int P => new int[1].Length; }", "the attribute [Obsolete] on a property")]
  public void Refusals_AreNamed(string members, string types, string what) => IsRefused(members, types, what);

}
