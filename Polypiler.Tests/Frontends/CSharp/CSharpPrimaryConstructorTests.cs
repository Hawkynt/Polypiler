using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Primary constructors of classes, <c>class State(byte[] data, int size)</c> (#3136): what the module computes
/// against the C# compiler's build of the same source, the parameters that become fields, and the refusals.
/// </summary>
[TestFixture]
public sealed class CSharpPrimaryConstructorTests {

  private static string Snippet(string types, string body) => body.Length == 0 ? types : $"using System; {(types.Contains("Sum()") ? "using System.Linq;" : "")}\n#pragma warning disable CS9107, CS9113, CS9124, CS9179\n{types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";

  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = Snippet(types, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>The fields of a class: <c>name</c>, or <c>name!</c> for one that is not <c>readonly</c>.</summary>
  private static string Fields(IrModule module, string type)
    => string.Join(" ", module.Types.OfType<IrClassType>().Single(declared => declared.Name == type).Fields.Select(field => field.Name + (field.IsReadOnly ? "" : "!")));

  private static void IsRefused(string types, string body, string reason) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(reason));
  }

  /// <summary>Test design 1 and 3: a parameter is a field only where a member uses it, and <c>readonly</c> where none writes it.</summary>
  [TestCase("class A(int x) { readonly int _y = x * 2; public int G() => _y; }", "_y")]
  [TestCase("class A(int x) { public int G() => x + 1; }", "x")]
  [TestCase("class A(int x, int z) { int _y = x + z; public int G() { _y += x; return _y; } }", "x _y!")]
  [TestCase("class A(int x) { public int Y { get; } = x * 3; public int G() => Y; }", "Y")]
  [TestCase("class A(int x) { int Y => x * 3; public int G() => Y; }", "x")]
  [TestCase("class A(int x) { int Y { get => x; set { x = value * 2; } } public int G() { Y = 4; return Y; } }", "x!")]
  [TestCase("class A(int x) { readonly int[] _a = new int[(x & 7) + 1]; public int G() { _a[0] = x; return _a[0] + _a.Length; } }", "x _a")]
  [TestCase("class A(int x) { int _p = x, _q = x + 1; public int G() => _p * _q; }", "_p! _q!")]
  [TestCase("class A(int x) { int _y = 3; public int G() => _y; }", "_y!")]
  [TestCase("class A(int x) { public int G() => nameof(x).Length; }", "")]
  [TestCase("class A(int x) { int x = x + 1; public int G() => x; }", "x!")]
  [TestCase("class A(int @int) { public int G() => @int; }", "int")]
  [TestCase("class A(int x) { public int G() { var s = 0; for (var i = 0; i < x; ++i) s += Add(i); return s; } int Add(int i) => i * x; }", "x")]
  [TestCase("class A(int x) { public int G() { Func<int, int> f = v => v + x; return f(2); } }", "x")]
  public void Parameter_IsKeptWhereAMemberUsesIt(string type, string fields)
    => Assert.That(Fields(AgreesWithDotNet($"public sealed {type}", type.Contains(", int z") ? "return new A(n, 7).G();" : "return new A(n).G();"), "A"), Is.EqualTo(fields));

  /// <summary>Test design 2: each kind of write in a member.</summary>
  [TestCase("x = 4;")]
  [TestCase("x += 4;")]
  [TestCase("x++;")]
  [TestCase("--x;")]
  [TestCase("var y = x++ * 3; x += y;")]
  [TestCase("H.Set(ref x);")]
  [TestCase("H.Give(out x);")]
  [TestCase("int y; (y, x) = (x, 9); x += y;")]
  public void Parameter_IsWrittenInAMember(string write)
    => Assert.That(Fields(AgreesWithDotNet($"static class H {{ public static void Set(ref int v) => v += 5; public static void Give(out int v) => v = 6; }} public sealed class A(int x) {{ public int G() {{ {write} return x; }} }}",
      "var a = new A(n); var b = new A(n + 1); return a.G() * 100 + a.G() * 10 + b.G();"), "A"), Is.EqualTo("x!"));

  /// <summary>Test design 2: what looks like a write and is none, of the parameter.</summary>
  [TestCase("class A(int[] x) { public int G() { x[0] = 4; x[1]++; return x[0] + x[1]; } }", "new A([n, 2]).G()", "x")]
  [TestCase("class B { public int V; } public sealed class A(B x) { public int G() { x.V = 4; x.V++; return x.V; } }", "new A(new B()).G()", "x")]
  [TestCase("struct P { public int V; } public sealed class A(P x) { public int G() => x.V; }", "new A(new P { V = n }).G()", "x")]
  [TestCase("class A(int x) { public int G() { var y = 0; y = x; return (x) + (-x) * 2 + (~x) + y; } }", "new A(n).G()", "x")]
  public void Parameter_IsOnlyRead(string type, string value, string fields)
    => Assert.That(Fields(AgreesWithDotNet($"public {type}", $"return {value};"), "A"), Is.EqualTo(fields));

  /// <summary>Test design 3: default values, named arguments, a chained constructor, no parameter.</summary>
  [TestCase("class A(int x, int y = 4) { public int G() => x * y; }", "new A(n).G() + new A(n, 2).G() + new A(y: 3, x: n).G()")]
  [TestCase("class A(int x) { public A(int a, int b) : this(a * b) { } public A() : this(8) { _z = 1; } int _z = x; public int G() => x * 10 + _z; }", "new A(n).G() + new A(n, 2).G() + new A().G()")]
  [TestCase("class A() { public int G() => 3; }", "new A().G() + n")]
  [TestCase("class A(int x) { public int Z { get; set; } public int G() => x + Z; }", "new A(n) { Z = 4 }.G()")]
  public void Constructor_IsCalled(string type, string value) => AgreesWithDotNet($"public sealed {type}", $"var r = {(value.Contains('{') ? "0; var o = new A(n) { Z = 4 }; r = o.G()" : value)}; return r;");

  /// <summary>Test design 4: classes that derive, and the names of the fields both keep.</summary>
  [TestCase("class B(int x) { public int H() => x; } public sealed class A(int x) : B(x + 1) { public int G() => H() * 10; }", "")]
  [TestCase("class B(int x) { public int H() => x; } public sealed class A(int x) : B(x + 1) { public int G() => H() * 10 + x; }", "x2")]
  [TestCase("class B { readonly int x = 9; public int H() => x; } public sealed class A(int x) : B { public int G() => H() * 10 + x; }", "x2")]
  [TestCase("class B { readonly int x = 9; public int H() => x; } public sealed class A(int x, int x2) : B { public A(int v) : this(v, v + 1) { } public int G() => H() * 10 + x * x2; }", "x3 x2")]
  [TestCase("class B { public int x = 9; } public sealed class A(int x) : B { readonly int _y = x; public int G() => x * 10 + _y; }", "_y")]
  [TestCase("class B(int x) { public int H() => x; } public sealed class A : B { readonly int x = 3; public A(int v) : base(v) { } public int G() => H() * 10 + x; }", "x")]
  [TestCase("class B(int x) { public int H() => x; } public sealed class A(int v) : B(v) { int x() => v * 2; public int G() => H() * 10 + x(); }", "v")]
  [TestCase("class B(int x = 6) { public int H() => x; } public sealed class A(int v) : B { public int G() => H() * 10 + v; }", "v")]
  [TestCase("abstract class B(int a, bool up) { protected abstract int Step(int v); public int G() => up ? Step(a) : Step(-a); } public sealed class A(int k) : B(k, k > 1) { protected override int Step(int v) => v * k; }", "k")]
  [TestCase("class B(int v) { public int H() => v; } public sealed class A(int x) : B(x) { readonly int _y = ((x + 1) * 3 ^ x) > 4 ? -x : (byte)x; public int G() => _y; }", "_y")]
  public void DerivedClass_KeepsItsOwn(string types, string fields)
    => Assert.That(Fields(AgreesWithDotNet($"public {types}", "return new A(n).G();"), "A"), Is.EqualTo(fields));

  /// <summary>Test design 5: a generic class and a class nested in the static class.</summary>
  [TestCase("public sealed class A<T>(T x, int k) { readonly T[] _a = new T[k]; public T G() { _a[0] = x; return _a[k - 1]; } }", "var a = new A<long>(n, 1); var b = new A<int>(n, 2); return (int)a.G() * 10 + b.G();")]
  [TestCase("public static class Snippet { sealed class A(byte[] data, int from) { public int Next() => data[from++]; } public static int F(int n) { var a = new A([1, 2, 3, 4, 5, 6], n); return a.Next() * 10 + a.Next(); } }", "")]
  public void Class_IsGenericOrNested(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 5: the count of an array of arrays may change where it is a parameter the object keeps.</summary>
  [Test]
  public void KeptParameter_IsNoSteadyCount()
    => IsRefused("public sealed class A(int x) { public int G() { var a = new int[x][]; for (var i = 0; i < x; ++i) { a[i] = [i]; Less(); } return a.Length; } void Less() { --x; } }", "return new A(n).G();",
      "an array of arrays without its rows");

  /// <summary>Test design 6: what is refused, by name.</summary>
  [TestCase("class A(int x) { int _y = x++; public int G() => _y; }", "a parameter of a primary constructor written in an initializer")]
  [TestCase("class B(int v) { public int V = v; } public sealed class A(int x) : B(x++) { public int G() => V + x; }", "a parameter of a primary constructor written in an initializer")]
  [TestCase("class A(int x) { readonly Func<int> _f = () => x; public int G() { ++x; return _f(); } }", "a lambda in an initializer over a parameter of a primary constructor that a member writes")]
  [TestCase("class A(int x) { readonly int _s = (from v in new[] { 1, 2 } select v * x).Sum(); public int G() { ++x; return _s; } }", "a lambda in an initializer over a parameter of a primary constructor that a member writes")]
  [TestCase("class B(int v) { public int V = v; } public sealed class A(int x) : B(x) { readonly int[] _a = new int[x]; public int G() => _a.Length; }", "an initializer of a field of a derived class that is not a constant")]
  [TestCase("class B(int v) { public int V = v; } public sealed class A(int x) : B(x) { readonly int _a = 5 / x; public int G() => _a; }", "an initializer of a field of a derived class that is not a constant")]
  [TestCase("class B(int v) { public int V = v; } public sealed class A(int x) : B(x) { readonly byte _a = checked((byte)x); public int G() => _a; }", "an initializer of a field of a derived class that is not a constant")]
  [TestCase("class B { protected int V = 1; } public sealed class A(int x) : B { public int G() => x; }", "deriving from B, which is refused")]
  [TestCase("struct A(int x) { public int V; public int G() => V; }", "a primary constructor of a struct")]
  public void Refused_ByName(string types, string reason) => IsRefused($"public {types}", "var a = new A(n); return a.G();", reason);

  /// <summary>Test design 6: parameters no field can hold, or no constructor can take.</summary>
  [TestCase("class A(System.Collections.Generic.List<string> x) { public int G() => x.Count; }", "var a = new A(new()); return a.G();", "a field of the type list<str>")]
  [TestCase("class A(ref int x) { readonly int _y = x; public int G() => _y; }", "var a = new A(ref n); return a.G();", "ref")]
  public void Refused_ByTheParameter(string types, string body, string reason) => IsRefused($"public {types}", body, reason);

}
