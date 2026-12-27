using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Default parameter values and named arguments (#2893): what the imported module computes against the
/// C# compiler's build of the same source, the defaults a declaration keeps, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpDefaultParameterTests {

  private const string Header = "#nullable disable\nusing System;\n";

  /// <summary>The source imported, verified and run by the interpreter, against the C# compiler's build of it, for each call of F.</summary>
  private static IrModule AgreesWithDotNet(string source, params object[][] calls) {
    var module = PrototypeFixture.Import("Snippet.cs", Header + source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    foreach (var arguments in calls.Length == 0 ? [[]] : calls) {
      var call = new PrototypeCall("F", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(GeneratedCSharp.Compile(Header + source, false).Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Snippet(string members, string types = "") => $"{types} public static class Snippet {{ {members} }}";

  /// <summary>Test design 1 and 3: a call of a host method that passes no, one and every argument.</summary>
  [TestCase("G()"), TestCase("G(1)"), TestCase("G(1, 2)"), TestCase("G(1, 2, 3)"), TestCase("G(c: 7)"), TestCase("G(1, c: 7)"), TestCase("G(b: 7)"), TestCase("G(a: 1, 2)")]
  public void HostMethod_PassesTheDefaults(string call)
    => AgreesWithDotNet(Snippet($"static int G(int a = 10, int b = 20, int c = 30) => a * 10000 + b * 100 + c; public static int F() => {call};"));

  /// <summary>Test design 1: every other declaration whose call leaves arguments out or names them.</summary>
  [TestCase("static T Pick<T>(T a, T b, bool second = true) => second ? b : a; public static int F() => Pick(1, 2) * 10 + Pick(1, 2, second: false);", "", TestName = "generic method")]
  [TestCase("public static int F() { return G() * 10 + G(b: 3); int G(int a = 1, int b = 2) => a - b; }", "", TestName = "local function")]
  [TestCase("public static int F() { Step f = (a, b) => a - b; return f() * 10 + f(b: 3) + f.Invoke(b: 1, a: 9); }", "public delegate int Step(int a = 1, int b = 2);", TestName = "delegate")]
  [TestCase("public static int F() { var d = new D(4); return d.M() * 100 + d.M(b: 7) + D.S(); }",
    "public sealed class D { int _v; public D(int v) { _v = v; } public int M(int a = 2, int b = 3) => _v * a - b; public static int S(int x = 6) => x; }", TestName = "method")]
  [TestCase("public static int F() => new D().V * 10000 + new D(b: 9).V * 100 + new D(1).V;",
    "public sealed class D { public int V; public int Extra; public D(int a = 7, int b = 8) { V = a * 10 + b; } }", TestName = "constructor")]
  [TestCase("static int Twice(in int a = 21) => a * 2; public static int F(){ int x = 4; return Twice() * 100 + Twice(in x); }", "", TestName = "in parameter")]
  [TestCase("public static int F() { var d = new D(b: 2, a: 1) { Extra = 5 }; return d.V * 10 + d.Extra; }",
    "public sealed class D { public int V; public int Extra; public D(int a = 7, int b = 8) { V = a * 10 + b; } }", TestName = "constructor with an initializer")]
  [TestCase("public static int F() => new D(true).V;", "public sealed class D { public int V; public D(int a, int b = 8) { V = a * 10 + b; } public D(bool x) : this(a: 3) { } }", TestName = "this")]
  [TestCase("public static int F() => new E().V;", "public class D { public int V; public D(int a, int b = 8) { V = a * 10 + b; } } public sealed class E : D { public E() : base(b: 1, a: 2) { } }", TestName = "base")]
  [TestCase("public static int F() => new E().V * 100 + new G().V;",
    "public class D { public int V; public D(int a = 4, int b = 8) { V = a * 10 + b; } } public sealed class E : D { public E() { V++; } } public sealed class G : D { }", TestName = "base constructor nobody writes")]
  [TestCase("public static int F() => new E().V;",
    "public class D { public int V; private D() { V = 1; } protected D(int a = 4) { V = a; } public static int Q() => new D().V; } public sealed class E : D { }", TestName = "base constructor out of reach")]
  public void OtherDeclarations_PassTheDefaults(string members, string types) => AgreesWithDotNet(Snippet(members, types));

  /// <summary>Test design 7: the default is that of the declaration the receiver's static type has, whatever runs.</summary>
  [Test]
  public void Dispatch_TakesTheDefaultOfTheStaticType() => AgreesWithDotNet(Snippet("""
    public static int F() {
      B asClass = new B(); A asBase = asClass; I asInterface = asClass; A own = new A();
      return asClass.M() * 1000000 + asBase.M() * 10000 + asInterface.M() * 100 + own.M();
    }
    """, """
    public interface I { int M(int x = 3); }
    public class A : I { public virtual int M(int x = 1) => x; }
    public sealed class B : A { public override int M(int x = 2) => x + 10; }
    """));

  /// <summary>Test design 4 and 5: a constant of every kind and at its limits reaches the callee.</summary>
  [TestCase("long", "long.MinValue"), TestCase("ulong", "ulong.MaxValue"), TestCase("sbyte", "-128"), TestCase("ushort", "Poly"), TestCase("byte", "default")]
  [TestCase("char", "char.MaxValue"), TestCase("bool", "true"), TestCase("bool", "default"), TestCase("string", "\"a\\n\""), TestCase("double", "double.NaN")]
  [TestCase("double", "-0.0"), TestCase("float", "1"), TestCase("float", "float.PositiveInfinity"), TestCase("double", "1.5f"), TestCase("ulong", "7")]
  public void Constants_KeepTheirValue(string type, string value)
    => AgreesWithDotNet(Snippet($"const ushort Poly = 0xA001; static {type} G(int a, {type} b = {value}) => b; public static {type} F() => G(1);"));

  /// <summary>Test design 5: an enum member, and what is no value of a nullable, an object, an array and a delegate.</summary>
  [TestCase("static int G(Mode m = Mode.Fast) => (int)m; public static int F() => G();")]
  [TestCase("static int G(Mode m = default) => (int)m; public static int F() => G();")]
  [TestCase("static int G(int? n = null) => n ?? 5; public static int F() => G() * 10 + G(3);")]
  [TestCase("static int G(D d = null) => d == null ? 5 : d.V; public static int F() => G() * 10 + G(new D());")]
  [TestCase("static int G(int[] a = null) => a == null ? 5 : a.Length; public static int F() => G() * 10 + G(new int[3]);")]
  [TestCase("static int G(Func<int, int> f = null) => f == null ? 5 : f(1); public static int F() => G() * 10 + G(x => x + 1);")]
  public void AbsentValues_AndEnums(string members) => AgreesWithDotNet(Snippet(members, "public enum Mode { Slow, Fast = 4 } public sealed class D { public int V = 2; }"));

  /// <summary>A span or a memory that is left out is an empty one (#3174), of every declaration and beside other defaults and names.</summary>
  [TestCase("static int G(ReadOnlySpan<byte> p = default) => p.Length; public static int F() => G() * 10 + G(new byte[3]) + G(p: [1, 2]);")]
  [TestCase("static int G(Span<int> p = default) { p.Clear(); return p.IsEmpty ? 5 : p.Length; } public static int F() => G() * 10 + G(new int[3]);")]
  [TestCase("static int G(ReadOnlyMemory<byte> p = default) => p.Length + 1; public static int F() => G() * 10 + G(new byte[3]);")]
  [TestCase("static int G(Memory<ushort> p = default) => p.Span.Length + 1; public static int F() => G() * 10 + G(new ushort[3]);")]
  [TestCase("static int G(ReadOnlySpan<byte> d, int n = 32, ReadOnlySpan<byte> p = default) => d.Length * 100 + n + p.Length; public static int F() => G([1]) + G([1], 2) + G([1], p: [1, 2, 3]) + G([1], 4, [5]);")]
  [TestCase("static int G(ReadOnlySpan<byte> p = default, ReadOnlySpan<double> q = default, int n = 7) => p.Length * 100 + q.Length * 10 + n; public static int F() => G() + G(n: 2) + G([1], n: 3) + G(q: [1.5]);")]
  [TestCase("public static int F() { return G(1) + G(1, [2, 3]); int G(int a, ReadOnlySpan<byte> p = default) => a * 10 + p.Length; }")]
  [TestCase("sealed class D { public int V; public D(int a, ReadOnlySpan<byte> p = default) { V = a * 10 + p.Length; } public int M(ReadOnlySpan<byte> p = default) => V + p.Length; } public static int F() => new D(1).M() * 100 + new D(2, [3]).M([4, 5]);")]
  [TestCase("static int G(ReadOnlySpan<byte> p = default) => p[0]; public static int F() { try { return G(); } catch (IndexOutOfRangeException) { return -1; } }")]
  public void SpanLeftOut_IsEmpty(string members) => AgreesWithDotNet(Snippet(members));

  /// <summary>The C# written back keeps the defaults behind the last span; that one and those before it are given by every caller (#3174).</summary>
  [TestCase("int n = 32, ReadOnlySpan<byte> p = default", 0), TestCase("ReadOnlySpan<byte> p = default, int n = 32", 1), TestCase("int a = 1, ReadOnlySpan<byte> p = default, int n = 32, bool b = true", 2)]
  public void DefaultsBehindASpan_AreWrittenBack(string parameters, int kept) {
    var module = AgreesWithDotNet(Snippet($"public static int G({parameters}) => n + p.Length; public static int F() => G();"));
    Assert.That(module.Functions.Single(function => function.Name == "G").Defaults, Has.Count.EqualTo(kept));
    foreach (var target in new[] { CSharpProfile.Parse("net10.0"), CSharpProfile.Parse("net2.0") }) {
      var text = LegalizedCSharp.Emit(module, target)[0].Content;
      Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    }
  }

  /// <summary>Test design 6: names that change no order of effects.</summary>
  [TestCase("Sub(b: 1, a: 2)"), TestCase("Sub(b: x, a: y)"), TestCase("Sub(a: N(), b: N())"), TestCase("Sub(b: 1, a: N())"), TestCase("Sub(b: N(), a: 1)")]
  [TestCase("Sub(c: 5, a: N(), b: N())"), TestCase("Sub(c: N(), b: x - y)", false), TestCase("Sub(b: N() + x, c: N(), a: 3)"), TestCase("Text(t: \"b\", s: \"a\").Length * N()")]
  public void NamedArguments_KeepTheOrderOfEffects(string call, bool admitted = true) {
    var source = Snippet($"static int s; static int N() => ++s; static string Text(string s, string t) => s + t; static int Sub(int a = 9, int b = 8, int c = 7) => a * 100 + b * 10 + c; public static int F(int x, int y) => {call};");
    if (admitted)
      AgreesWithDotNet(source, [4, 2]);
    else
      Assert.That(Refusal(source), Is.EqualTo("'named arguments with effects in an order other than that of the parameters' is not supported yet"));
  }

  /// <summary>Test design 2: the C# written back shows the defaults - optional parameters from C# 4 on, overloads below it - and compiles.</summary>
  [TestCase("net10.0", "int b = 5, bool c = true"), TestCase("net2.0", "Add(a, b, true)")]
  public void Defaults_AreWrittenBack(string profile, string expected) {
    var module = AgreesWithDotNet(Snippet("public static int Add(int a, int b = 5, bool c = true) => c ? a + b : a - b; public static int F() => Add(1);"));
    Assert.That(module.Functions.Single(function => function.Name == "Add").Defaults, Has.Count.EqualTo(2));
    Assert.That(module.Functions.Single(function => function.Name == "F").Defaults, Is.Empty);
    var target = CSharpProfile.Parse(profile);
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(text, Does.Contain(expected));
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>Test design 1 and 2: classes, interfaces and constructors with defaults are written back and compile.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void ClassDefaults_AreWrittenBack(string profile) {
    var module = PrototypeFixture.Import("Snippet.cs", Header + Snippet("public static int F() { I i = new A(); return i.M() + new A(2).M(x: 4); }",
      "public interface I { int M(int x = 3); } public sealed class X : I { int I.M(int x) => x; } public class A : I { readonly int _v; public A(int v = 1) { _v = v; } public virtual int M(int x = 1) => x * _v; }"));
    var target = CSharpProfile.Parse(profile);
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>Test design 2: a default an explicit implementation repeats, which no call reaches, is not written back.</summary>
  [Test]
  public void ExplicitImplementation_KeepsNoDefault() {
    var result = CSharpFrontend.Import("Snippet.cs", Header + Snippet("public static int F() { I i = new X(); return i.M(); }",
      "public interface I { int M(int x = 3); } public sealed class X : I { int I.M(int x = 9) => x; }"));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "X.M").Defaults, Is.Empty);
    Assert.That(PrototypeFixture.InterpretedOutcome(result.Module, new PrototypeCall("F", [])).ToString(), Does.Contain("3"));
  }

  private static string Refusal(string source) {
    var result = CSharpFrontend.Import("Snippet.cs", Header + source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics[0].Code, Is.EqualTo(CSharpFrontend.Unsupported));
    return result.Diagnostics[0].Message;
  }

  /// <summary>Test design 8 and 9: a default outside the subset, and an argument of a kind the call does not take, refused by name.</summary>
  [TestCase("static int G(string s = null) => 1; public static int F() => 1;", "a default parameter value of the type string")]
  [TestCase("static int G(P p = default) => 1; public static int F() => 1;", "a default parameter value of the type P")]
  [TestCase("static int G(ReadOnlySpan<char> p = default) => 1; public static int F() => 1;", "System.ReadOnlySpan<char>")]
  [TestCase("static int G([System.Runtime.InteropServices.Optional] ReadOnlySpan<byte> p) => 1; public static int F() => 1;", "an attribute on a parameter with a default value")]
  [TestCase("static int G(int? n = 5) => 1; public static int F() => 1;", "a default parameter value of the type int?")]
  [TestCase("static int G([System.Runtime.CompilerServices.CallerLineNumber] int n = 0) => n; public static int F() => 1;", "an attribute on a parameter with a default value")]
  [TestCase("static int G([System.Runtime.InteropServices.Optional] int n) => n; public static int F() => 1;", "an attribute on a parameter with a default value")]
  [TestCase("public static int F() { return G(1); int G(int a, int? n = 5) => a; }", "a default parameter value of the type int?")]
  [TestCase("public static int F() { int x = 1; return new D().M(ref x); }", "a ref argument", "public sealed class D { public int M(ref int x) => x; }")]
  [TestCase("public static int F() => G(1, 2, 3); static int G(params int[] v) => v.Length;", "a params parameter")]
  [TestCase("public static int F() => G(); static int G(params int[] v) => v.Length;", "a params parameter")]
  [TestCase("public static int F(int a) => Math.Max(val2: a, val1: 1);", "InvocationExpression")]
  public void Refusals_AreNamed(string members, string what, string types = "public struct P { public int X; }") {
    var result = CSharpFrontend.Import("Snippet.cs", Header + Snippet(members, types));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo($"'{what}' is not supported yet"), string.Join("\n", result.Diagnostics));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo(CSharpFrontend.Unsupported));
  }

}
