using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Private and internal methods of a class that take parameters by reference (#3702): what the module computes,
/// interpreted and written back as C#, against the C# compiler's build of the same source, and the shape of the IR.
/// </summary>
[TestFixture]
public sealed class CSharpLooseMethodTests {

  private static string Snippet(string types, string body) => $"using System; {types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";

  private static IrModule AgreesWithDotNet(string types, string body = "return new A().G(n);") {
    var source = Snippet(types, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Refusal(string types, string body = "return n;") {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo(CSharpFrontend.Unsupported));
    return result.Diagnostics[0].Message;
  }

  /// <summary>Test design 1: every mode, every place, and what aliases it.</summary>
  [TestCase("int _x = 4; void M(ref int r) { r += 3; _x *= 2; r -= 1; } public int G(int n) { M(ref _x); this.M(ref this._x); return _x + n; }", TestName = "a field of the object, which the method writes too")]
  [TestCase("ushort _x = 65530; ushort _y = 3; void M(ref ushort r) { r += 9; } public int G(int n) { if (n > 0) M(ref _x); else M(ref _y); return _x * 10 + _y; }", TestName = "one field or the other")]
  [TestCase("void M(ref int r, int by) { r += by; } public int G(int n) { var v = 5; M(ref v, n); M(by: 2, r: ref v); return v; }", TestName = "a local and named arguments")]
  [TestCase("int[] _d = { 1, 2, 3 }; void M(ref int r) { r *= 5; } public int G(int n) { M(ref _d[n]); return _d[0] + _d[1] + _d[2]; }", TestName = "an element, also one outside the array")]
  [TestCase("static int _s = 2; void M(ref int r) { r += 7; } public int G(int n) { _s = n; M(ref _s); return _s; }", TestName = "a static field")]
  [TestCase("void N(ref int r) { ++r; } void M(ref int r) { N(ref r); N(ref r); } public int G(int n) { M(ref n); return n; }", TestName = "a parameter passed on")]
  [TestCase("int _k = 3; bool M(int v, out int half) { half = v / 2 + _k; return v % 2 == 0; } public int G(int n) { var even = M(n, out var h); return even ? h : -h; }", TestName = "out var")]
  [TestCase("int _k = 3; bool M(int v, out int half) { half = v / 2; ++_k; return v % 2 == 0; } public int G(int n) => (M(n, out _) ? 1 : 0) + _k;", TestName = "a discard")]
  [TestCase("int _x = 3; int M(in int v) { _x += 1; return v * 2; } public int G(int n) => M(in _x) + M(n + 1);", TestName = "in, of a field the method writes and of a value")]
  [TestCase("int M(ref readonly int v) => v * 2; public int G(int n) => M(in n);", TestName = "ref readonly")]
  [TestCase("static void Swap(ref int a, ref int b) { var t = a; a = b; b = t; } int _x = 1; int _y = 2; public int G(int n) { Swap(ref _x, ref _y); A.Swap(ref _x, ref n); return _x * 10 + _y; }", TestName = "a static method")]
  [TestCase("int _c; void M(ref int r, int depth) { if (depth <= 0) return; ++_c; r += depth; M(ref r, depth - 1); } public int G(int n) { var v = 0; M(ref v, n); return v * 10 + _c; }", TestName = "a method that calls itself")]
  [TestCase("void M(ref int r) { r += 1; } void M(ref long r) { r += 2; } static void M(ref int r, int by) { r += by; } public int G(int n) { var l = 4L; M(ref n); M(ref l); M(ref n, 9); return n * 100 + (int)l; }", TestName = "overloads")]
  [TestCase("int M(ReadOnlySpan<byte> d, ref int at) => d[at++]; public int G(int n) { byte[] d = { 3, 4, 5 }; var at = 0; var a = M(d, ref at); var b = M(d, ref at); return a * 100 + b * 10 + at + n; }", TestName = "a span and a position")]
  [TestCase("int _p; int M(int[] d, ref int at) { var v = d[at++]; _p += v; return v; } public int G(int n) { var at = 1; while (at < 4) M(new[] { n, 2, 3, 4 }, ref at); return _p * 10 + at; }", TestName = "a step of the parameter")]
  [TestCase("int[] _d; void M(ref int[] r) { r = new[] { 7, 8 }; } public int G(int n) { M(ref _d); return _d[1] + n; }", TestName = "an array")]
  public void Method_IsImported(string members) => AgreesWithDotNet($"public class A {{ {members} }}");

  /// <summary>Test design 2: what such a method uses of its class.</summary>
  [TestCase("int _v = 3; int P { get; set; } = 4; int Q => P * 2; const int K = 5; static int _t = 6; static readonly int[] T = { 1, 2 }; int N(int x) => x + _v; static int S(int x) => x - 1;",
    "{ P += 1; r += _v + P + Q + K + _t + T[1] + N(2) + S(3) + this.N(1); }", TestName = "fields, properties, methods, statics and constants")]
  [TestCase("private sealed class M { public int V = 8; public M Next; } M _m = new M(); M Of() => _m;", "{ var m = Of(); var o = new M(); o.V = 2; o.Next = m; M p = o; r += p.Next.V + p.V; }", TestName = "a private class")]
  [TestCase("private enum E { X = 3, Y } E _e = E.Y;", "{ r += _e == E.Y ? (int)E.X : 1; }", TestName = "a private enum")]
  [TestCase("private struct P { public int X; }", "{ var p = new P(); p.X = 4; r += p.X; }", TestName = "a private struct")]
  [TestCase("private class L { public class I { public int W = 5; } }", "{ r += new L.I().W; }", TestName = "a class in a private class")]
  [TestCase("", "{ var twice = (int x) => x * 2; r = twice(r); }", TestName = "a lambda of its own")]
  public void Class_IsUsedByTheMethod(string members, string body)
    => AgreesWithDotNet($"public class A {{ {members} void Do(ref int r) {body} public int G(int n) {{ Do(ref n); return n; }} }}");

  /// <summary>Test design 2: protected members of a base class, which a derived class overrides.</summary>
  [Test]
  public void ProtectedMembers_AreUsedByTheMethod() => AgreesWithDotNet(
    "public abstract class B { internal int _b = 2; protected virtual int V() => 1; protected int W() => _b * 3; protected abstract int U(); } "
    + "public class A : B { void M(ref int r) { r += _b + V() + W() + U() + base.W(); } protected override int V() => 5; protected override int U() => 6; public int G(int n) { M(ref n); return n; } }");

  /// <summary>Test design 3: where the method stands and who may see it.</summary>
  [TestCase("public class A { internal void M(ref int r) { r += 2; } public int G(int n) { M(ref n); return n; } }", TestName = "internal")]
  [TestCase("public record A { int _x = 1; void M(ref int r) { r += _x; } public int G(int n) { M(ref n); return n; } }", TestName = "in a record")]
  [TestCase("public class A { sealed class N { int _x = 3; void M(ref int r) { r += _x; } public int H(int n) { M(ref n); return n; } } public int G(int n) => new N().H(n); }", TestName = "in a nested class")]
  [TestCase("public class A { static void M(ref int r) { r += 2; } sealed class N { public int H(int n) { M(ref n); return n; } } public int G(int n) => new N().H(n); }", TestName = "static, called by a nested class")]
  [TestCase("public partial class A { int _x = 3; public int G(int n) { M(ref n); return n + _x; } } public partial class A { void M(ref int r) { r += _x; ++_x; } }", TestName = "in a partial class")]
  [TestCase("public class A { int _x; public A() { M(ref _x); } void M(ref int r) { r = 6; } public int G(int n) => _x + n; }", TestName = "called by a constructor")]
  [TestCase("public class B { int _x = 4; internal void M(ref int r) { r += _x; } } public class A : B { public int G(int n) { M(ref n); this.M(ref n); base.M(ref n); return n; } }", TestName = "in a base class, called by a derived one")]
  [TestCase("public class A { readonly int _x; public A() { M(ref _x); } static void M(ref int r) { r += 5; } public int G(int n) => _x + n; }", TestName = "with a read-only field of the object being made")]
  [TestCase("public class A { internal static void M(ref int r) { r += 2; } public int G(int n) => n; }", "A.M(ref n); return n;", TestName = "static, called by another class")]
  public void Place_DoesNotMatter(string types, string body = "return new A().G(n);") => AgreesWithDotNet(types, body);

  /// <summary>Test design 4: names that are taken.</summary>
  [TestCase("public class A_M { public int V = 1; } public class A { void M(ref int r) { r += new A_M().V; } public int G(int n) { M(ref n); return n; } }", "A_M_2", "a")]
  [TestCase("public class A { int _x = 2; void M(ref int a) { a += _x; } public int G(int n) { M(ref n); return n; } }", "A_M", "a2")]
  public void Names_AreToldApart(string types, string function, string receiver) {
    var made = AgreesWithDotNet(types).Functions.Single(candidate => candidate.Name == function);
    Assert.That(made.Parameters[0].Name, Is.EqualTo(receiver));
  }

  /// <summary>Test design 5: the function is no member and not exported, and only what it uses is internal.</summary>
  [Test]
  public void Shape_IsAFunctionOfTheModule() {
    var module = AgreesWithDotNet("public class A { int _used = 1; int _kept = 2; int Kept() => _kept; void M(ref int r) { r += _used; } public int G(int n) { M(ref n); return n + Kept(); } }");
    var type = module.Types.OfType<IrClassType>().Single(candidate => candidate.Name == "A");
    var function = module.Functions.Single(candidate => candidate.Name == "A_M");
    Assert.That(function.IsPublic, Is.False);
    Assert.That(function.Parameters.Select(parameter => parameter.Mode), Is.EqualTo(new[] { IrLocalMode.Value, IrLocalMode.Ref }));
    Assert.That(type.Methods.Select(method => method.Name), Is.EqualTo(new[] { "Kept", "G" }));
    Assert.That(type.Methods[0].Visibility, Is.EqualTo(IrVisibility.Private));
    Assert.That(type.Fields.Select(field => field.Visibility), Is.EqualTo(new[] { IrVisibility.Internal, IrVisibility.Private }));
  }

  /// <summary>Out variables of one name in scopes that do not overlap (#3708): one variable where all are alike, else one each.</summary>
  [TestCase("if (n > 1) { var s = H.M(n, out var c); return c ? s + 1 : s; } else { var s = H.M(n + 1, out bool c); return c ? s + 5 : s; }", 1, TestName = "two branches")]
  [TestCase("var s = 0; for (var i = 0; i < 4; ++i) switch (n + i & 3) { case 0: { s += H.M(i, out var c); if (c) ++s; break; } case 1: { s += H.M(i * 2, out var c); if (c) s += 2; break; } default: { s ^= H.M(n, out var c); if (c) s += 3; break; } } return s;", 1, TestName = "sections in a loop")]
  [TestCase("if (n > 1) { var c = n * 3; return c; } else { var s = H.M(n + 5, out var c); return c ? s + 5 : s; }", 2, TestName = "a plain variable before")]
  [TestCase("if (n > 1) { var s = H.M(n + 5, out var c); return c ? s + 5 : s; } else { var c = n * 3; return c; }", 2, TestName = "a plain variable after")]
  [TestCase("if (n > 1) { H.M(n, out var c); return c ? 1 : 2; } else { H.L(n, out var c); return (int)c; }", 2, TestName = "another type")]
  [TestCase("var c2 = 4; if (n > 1) { H.M(n, out var c); return c ? c2 : 2; } else { H.L(n, out var c); return (int)c + c2; }", 2, TestName = "a taken number")]
  [TestCase("Func<int> f; if (n > 1) { H.M(n, out var c); f = () => c ? 1 : 2; } else { H.M(n + 2, out var c); f = () => c ? 3 : 4; } return f();", 2, TestName = "a lambda that captures it")]
  [TestCase("var s = 0; foreach (var c in new[] { 1, n }) s = s * 10 + c; if (n > 1) s += H.M(n, out var c) + (c ? 1 : 2); return s;", 2, TestName = "the variable of a foreach")]
  [TestCase("var s = 0; try { if (n == 0) throw new ArgumentException(\"abc\"); } catch (ArgumentException c) { s = c.Message.Length; } if (n > 1) { s += H.M(n, out var c); if (c) ++s; } return s;", 2, TestName = "the exception of a catch")]
  public void OutVariables_MayShareAName(string body, int variables) {
    var module = AgreesWithDotNet("public class H { internal static int M(int v, out bool c) { c = v > 2; return v * 2; } internal static void L(int v, out long c) { c = v + 7L; } }", body);
    var named = module.Functions.Single(function => function.Name == "F").Locals.Select(local => local.Name).Where(name => name is ['c', .. var rest] && rest.All(char.IsDigit));
    Assert.That(named.Count(), Is.EqualTo(body.Contains("c2", System.StringComparison.Ordinal) ? variables + 1 : variables));
  }

  /// <summary>Test design 6: what stays outside, by name.</summary>
  [TestCase("public class A { public void M(ref int r) { ++r; } }", "the public method M, which takes a parameter by reference and which nothing in the source calls", TestName = "public and called by nothing")]
  [TestCase("public class A { public void M(ref int r) { if (r > 0) { --r; M(ref r); } } }", "the public method M, which", TestName = "public and called by itself alone")]
  [TestCase("public class A { protected void M(out int r) { r = 1; } }", "the protected method M, which", TestName = "protected and called by nothing")]
  [TestCase("public class A { protected internal static void M(out int r) { r = 1; } }", "the protected method M, which", TestName = "protected internal and called by nothing")]
  [TestCase("public interface I { void M(ref int r); } public class A : I { public void M(ref int r) { ++r; } public int G(int n) { M(ref n); return n; } }", "ref", TestName = "a public member of an interface")]
  [TestCase("public class A { internal virtual void M(in int r) { } }", "in", TestName = "virtual")]
  [TestCase("public abstract class A { internal abstract void M(ref int r); }", "ref", TestName = "abstract")]
  [TestCase("public interface I { void M(ref int r); } public class A : I { void I.M(ref int r) { ++r; } }", "ref", TestName = "a member of an interface")]
  [TestCase("public class A { public A(ref int r) { ++r; } }", "ref", TestName = "a constructor")]
  [TestCase("public struct P { public int X; } public class A { void M(ref P p) { p.X = 1; } }", "ref", TestName = "a struct by reference")]
  public void Refused_AtTheParameter(string types, string word) => Assert.That(Refusal(types), Does.Contain(word));

  /// <summary>Test design 6: a generic class is lowered for an instantiation, where its methods stay as they are.</summary>
  [Test]
  public void GenericClass_IsRefused()
    => Assert.That(Refusal("public class B<T> { void M(ref int r) { ++r; } public int G(int n) { M(ref n); return n; } }", "return new B<int>().G(n);"), Does.Contain("ref"));

  /// <summary>Test design 6: a call that is not made without an object, and the method as a value.</summary>
  [TestCase("public class A { public void M(ref int r) { ++r; } public int G(A other, int n) { other?.M(ref n); return n; } }", "ConditionalAccessExpression")]
  [TestCase("public delegate void D(ref int r); public class A { void M(ref int r) { ++r; } public int G(int n) { D d = M; d(ref n); return n; } }", "ref")]
  [TestCase("public class B { public virtual int V() => 1; } public class A : B { public override int V() => 2; void M(ref int r) { r += base.V(); } public int G(int n) { M(ref n); return n; } }", "a call of the virtual base.V in a method that takes a parameter by reference")]
  public void Use_IsRefused(string types, string message) => Assert.That(Refusal(types), Does.Contain(message));

  /// <summary>#4471, test design 1: the expression that names the object.</summary>
  [TestCase("var c = new C(); c.M(ref n); c.M(ref n); return n;", TestName = "object: a variable")]
  [TestCase("static int T(C c, int v) { c.M(ref v); return v; } return T(new C(), n);", TestName = "object: a parameter")]
  [TestCase("new C().M(ref n); return n;", TestName = "object: a new object")]
  [TestCase("(new C()).M(ref n); return n;", TestName = "object: in parentheses")]
  [TestCase("return new H().G(n);", TestName = "object: a field, an element, a property and the result of a call")]
  [TestCase("var c = new C(); return c.Q(n, out var half) + half * 3 + (c.Q(n + 1, out _) & 7);", TestName = "object: out")]
  [TestCase("var c = new C(); var v = n * 2; return c.R(in v) + c.R(n + 4);", TestName = "object: in")]
  [TestCase("var c = new C(); c.M(ref c.F); c.M(ref c.F); return c.F + n;", TestName = "object: a field of the object by reference")]
  [TestCase("var c = new C(); var d = c; c.P(ref n, c = new C()); return n * 10 + c.F + d.F;", TestName = "object: replaced by an argument")]
  [TestCase("var c = new C(); Func<int> f = () => { var v = n; c.M(ref v); return v; }; return f() + f();", TestName = "object: in a lambda")]
  public void Object_IsAnyExpression(string body) {
    var module = AgreesWithDotNet("public sealed class C { public int F = 3; public void M(ref int r) { F += 2; r += F; } internal int Q(int v, out int half) { half = v / 2; return v * F; } internal int R(in int v) { ++F; return v * F; } internal void P(ref int r, C o) { F += 5; r += F + o.F; } } "
      + "public class H { readonly C _c = new(); readonly System.Collections.Generic.List<C> _d = [new(), new()]; public C E { get; } = new(); C Next() { _c.F += 7; return _c; } public int G(int n) { _c.M(ref n); this._d[1].M(ref n); _d[0].M(ref _d[1].F); E.M(ref n); Next().M(ref n); return n * 10 + _d[1].F; } }",
      body);
    Assert.That(module.Caveats, Does.Contain(CSharpFrontend.MethodByReference));
  }

  /// <summary>#4471, test design 2: what is declared and what the object is.</summary>
  [TestCase("public class A { public static void M(ref int r) { r += 2; } }", "A.M(ref n); return n;", true, TestName = "a public static method")]
  [TestCase("public class A { protected void M(ref int r) { r += 2; } public int G(int n) { M(ref n); return n; } }", "return new A().G(n);", true, TestName = "a protected method")]
  [TestCase("public class A { protected internal void M(ref int r) { r += 2; } }", "new A().M(ref n); return n;", true, TestName = "a protected internal method")]
  [TestCase("public class B { int _x = 4; public void M(ref int r) { r += _x; _x++; } } public class A : B { public int G(int n) { M(ref n); base.M(ref n); return n; } }", "var a = new A(); a.M(ref n); return a.G(n);", true, TestName = "a derived object")]
  [TestCase("public record A(int X) { public void M(ref int r) { r += X; } }", "new A(5).M(ref n); return n;", true, TestName = "a record")]
  [TestCase("internal class A { int _x = 4; public void M(ref int r) { r += _x; } }", "new A().M(ref n); return n;", false, TestName = "a public method of an internal class")]
  [TestCase("public class A { int _x = 4; internal void M(ref int r) { r += _x; } }", "new A().M(ref n); return n;", false, TestName = "an internal method")]
  [TestCase("public class A : System.IDisposable { int _x = 4; public void Dispose() { } public void M(ref int r) { r += _x; } }", "new A().M(ref n); return n;", true, TestName = "a class with an interface that has no such member")]
  [TestCase("public class A { public void M(ref int r, int d) { if (d > 0) { ++r; M(ref r, d - 1); } } }", "new A().M(ref n, 3); return n;", true, TestName = "a method that calls itself, called from outside")]
  public void Declaration_MayBeSeenOutside(string types, string body, bool isHidden)
    => Assert.That(AgreesWithDotNet(types, body).Caveats.Contains(CSharpFrontend.MethodByReference), Is.EqualTo(isHidden));

  /// <summary>#4471, test design 3: C# evaluates the arguments and does nothing of the method where there is no object.</summary>
  [TestCase("r += _x; _x = r;", false, TestName = "null: the object is read first")]
  [TestCase("var b = (r >> 1) * (uint)_x; r = (int)b;", false, TestName = "null: the object is read behind the parameter")]
  [TestCase("var k = 3; int u; u = k + r; _x = u; r = 9;", false, TestName = "null: a field is written behind variables")]
  [TestCase("if (_x > 2) r = 5; else r = 6;", false, TestName = "null: a condition reads the object")]
  [TestCase("if (r > 2) _x = 5; else _x = 6; r = 1;", false, TestName = "null: both branches write the object")]
  [TestCase("r = _d[1] + 4;", false, TestName = "null: an array of the object")]
  [TestCase("r += 5; r += _x;", true, TestName = "null: the parameter is written first")]
  [TestCase("if (r > 2) r += _x; else r = 8;", true, TestName = "null: one branch reads the object")]
  [TestCase("if (r > 2) r += _x; r = 8;", true, TestName = "null: a branch without another")]
  [TestCase("r = 7;", true, TestName = "null: the object is not used")]
  [TestCase("", true, TestName = "null: an empty body")]
  [TestCase("r = 100 / (r - r) + _x;", true, TestName = "null: a trap in front of the object")]
  [TestCase("r = r > 2 ? _x : 4;", true, TestName = "null: one arm reads the object")]
  [TestCase("while (r < 3) r += _x + 1;", true, TestName = "null: a loop")]
  [TestCase("N(ref _x); r = 1;", true, TestName = "null: a field by reference")]
  [TestCase("_x = r++;", true, TestName = "null: a step of the parameter in the value of a field")]
  [TestCase("return;", true, TestName = "null: a return")]
  public void MissingObject_IsFoundAtTheCall(string body, bool isTested) {
    var module = AgreesWithDotNet($"public class A {{ int _x = 1; int[] _d = [1, 2]; static void N(ref int r) => r = 4; public int X() => _x; public void M(ref int r, int more) {{ {body} }} }}",
      "var x = n; var w = 0; var a = n > 1 ? null : new A(); try { a.M(ref x, w = 6); } catch (NullReferenceException) { return x * 10 + w; } return x * 100 + w;");
    var first = module.Functions.Single(function => function.Name == "A_M").Body.Statements.FirstOrDefault();
    Assert.That(first is IrIf { Condition: IrReferenceEquals, Then.Statements: [IrThrow] }, Is.EqualTo(isTested));
  }

  /// <summary>#4471, test design 3: a method that gives a value, and one nothing calls on another object, which tests nothing.</summary>
  [TestCase("public int M(ref int r) => _x + r;", "return new A().M(ref n) + n;", false)]
  [TestCase("public int M(ref int r) => r++ + _x;", "return new A().M(ref n) + n;", true)]
  [TestCase("public int M(ref int r) => r;", "return new A().M(ref n) + n;", true)]
  [TestCase("public int M(ref int r) => r; public int G(int n) => M(ref n) + this.M(ref n);", "return new A().G(n);", false)]
  public void Test_StandsWhereItIsNeeded(string members, string body, bool isTested) {
    var module = AgreesWithDotNet($"public class A {{ int _x = 1; public int X() => _x; {members} }}", body);
    Assert.That(module.Functions.Single(function => function.Name == "A_M").Body.Statements[0] is IrIf, Is.EqualTo(isTested));
  }

}
