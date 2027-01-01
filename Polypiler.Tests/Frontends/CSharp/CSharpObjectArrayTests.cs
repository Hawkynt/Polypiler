using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Arrays of objects (#4474): what the module computes, interpreted and written back as C#, against the C# compiler's
/// build of the same source, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class CSharpObjectArrayTests {

  private const string Types = "public class M { public int V = 1; public M() { } public M(int v) { V = v; } public virtual int Next(int x) { V += x; return V; } } "
    + "public sealed class D : M { public D(int v) : base(v) { } public override int Next(int x) { V += 2 * x; return V; } } ";

  private static string Snippet(string types, string body) => $"using System; {Types} {types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";

  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = Snippet(types, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 1, 2, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: where an array of objects stands and what is done with it.</summary>
  [TestCase("public class A { readonly M[] _m = new M[4]; public A() { for (var i = 0; i < 4; ++i) this._m[i] = new M(i); } public int G(int n) { var r = 0; foreach (var m in _m) r = r * 7 + m.Next(n); return r + _m[1].V; } }", "return new A().G(n);", TestName = "objects: a field its constructor fills")]
  [TestCase("public class A { readonly M[] _m; public A(int k) { _m = new M[k]; for (var i = 0; i < _m.Length; ++i) _m[i] = new(i); } public int G(int n) => _m[n & 1].Next(3) + _m.Length; }", "return new A(3).G(n);", TestName = "objects: a field of a length that is given")]
  [TestCase("public class A { public M[] P { get; } = [new M(3), new M(4)]; public M[] Q { get; set; } = []; }", "var a = new A(); a.Q = a.P; a.Q[1].Next(n); return a.P[1].V * 10 + a.Q.Length;", TestName = "objects: properties")]
  [TestCase("", "var a = new M[3]; for (var i = 0; i < a.Length; ++i) a[i] = new M(i + n); var r = 0; for (var i = a.Length - 1; i >= 0; --i) r = r * 5 + a[i].V; a[1] = a[2]; a[1].V = 9; return r * 10 + a[2].V;", TestName = "objects: a variable")]
  [TestCase("public class T { internal static int Sum(M[] a) { var s = 0; foreach (var m in a) s += m.V; return s; } internal static M[] Make(int k) { var a = new M[k]; for (var i = 0; i < k; ++i) a[i] = new M(i * i); return a; } }", "return T.Sum(T.Make(4)) * 10 + T.Sum(new[] { new M(n) });", TestName = "objects: a parameter and a result")]
  [TestCase("public class T { internal static int Sum(int k, params M[] a) { var s = k; foreach (var m in a) s = s * 3 + m.V; return s; } }", "return T.Sum(n) + T.Sum(n, new M(2)) * 5 + T.Sum(n, new M(2), new D(3)) * 7;", TestName = "objects: params")]
  [TestCase("public class A { M[] _m = [new M(1)]; public int G(int n) { var old = _m; _m = [new M(n), old[0], .. old]; return _m.Length * 100 + _m[0].V + _m[2].V; } }", "return new A().G(n);", TestName = "objects: a spread")]
  [TestCase("", "var a = new M[] { new(1), new(2) }; var b = (M[])a.Clone(); b[0] = new M(7); b[1].V = n; return a[0].V * 100 + a[1].V;", TestName = "objects: a clone")]
  [TestCase("", "var l = new System.Collections.Generic.List<M> { new M(n), new M(4) }; var a = l.ToArray(); l[0] = new M(9); a[1].V += n; return a[0].V * 100 + l[1].V * 10 + a.Length;", TestName = "objects: the elements of a list")]
  [TestCase("public sealed class Ring<T> { readonly T[] _a; int _n; public Ring(T[] a) { _a = a; } public T Next() => _a[_n++ % _a.Length]; }", "var r = new Ring<M>([new M(n), new M(5)]); var s = new Ring<long>([7, n]); r.Next(); return r.Next().V * 10 + r.Next().V + (int)s.Next();", TestName = "objects: an array of a type parameter")]
  public void Array_HoldsObjects(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 2: the kind of the elements.</summary>
  [TestCase("", "var a = new M[] { new D(n), new M(2) }; return a[0].Next(3) * 10 + a[1].Next(3);", TestName = "kind: a derived object")]
  [TestCase("", "M[] a = [new D(n), new D(2)]; return a[0].Next(3) * 10 + (a[1] is D ? 1 : 0);", TestName = "kind: derived objects alone")]
  [TestCase("public abstract class S { public abstract int A(int x); } public sealed class S1 : S { public override int A(int x) => x + 1; } public sealed class S2 : S { public override int A(int x) => x * 2; }", "S[] a = [new S1(), new S2()]; foreach (var s in a) n = s.A(n); return n;", TestName = "kind: an abstract class")]
  [TestCase("public interface I { int A(int x); } public sealed class S1 : I { public int A(int x) => x + 1; } public sealed class S2 : I { public int A(int x) => x * 2; }", "var a = new I[2]; a[0] = new S1(); a[1] = new S2(); foreach (var s in a) n = s.A(n); return n;", TestName = "kind: an interface")]
  [TestCase("public sealed record R(int X);", "var a = new[] { new R(n), new R(5) }; return (a[0] == a[1] ? 1 : 0) + a[1].X;", TestName = "kind: a record")]
  [TestCase("public sealed record R(M[] A);", "var a = new[] { new M(n) }; return (new R(a) == new R(a) ? 1 : 0) + (new R(a) == new R([a[0]]) ? 2 : 0) + new R(a).A[0].V * 4;", TestName = "kind: an array in a record, compared by identity")]
  [TestCase("public class A { sealed class N { public int V = 4; } readonly N[] _n = [new(), new()]; public int G(int n) { _n[1].V += n; return _n[0].V * 10 + _n[1].V; } }", "return new A().G(n);", TestName = "kind: a nested class")]
  [TestCase("", "var m = new M(n); var a = new[] { m, m }; a[0].V += 2; return a[1].V * 10 + (ReferenceEquals(a[0], a[1]) ? 1 : 0);", TestName = "kind: one object twice")]
  public void Element_IsAReference(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 3: lengths, places and objects that are not there.</summary>
  [TestCase("var a = new M[0]; return a.Length + n;", TestName = "bound: no element")]
  [TestCase("var a = new M[1]; a[0] = new M(n); return a[0].V;", TestName = "bound: one element")]
  [TestCase("var a = new[] { new M(3), new M(4) }; return a[n].V;", TestName = "bound: an index outside")]
  [TestCase("var a = new[] { new M(3), new M(4) }; a[n] = new M(8); return a[0].V;", TestName = "bound: a store outside")]
  [TestCase("var a = new M[] { new M(3), null }; return a[n & 1].V;", TestName = "bound: a missing element in a literal")]
  [TestCase("var a = new[] { new M(3), new M(4) }; a[1] = null; var r = 0; foreach (var m in a) if (m == null) ++r; else r += m.V; return r * 10 + (a[0]?.V ?? 7) + (a[1]?.V ?? 7);", TestName = "bound: an element that is taken away")]
  public void Place_MayBeEmptyOrMissing(string body) => AgreesWithDotNet("", body);

  /// <summary>Test design 4: elements that may be read while there are none.</summary>
  [TestCase("var a = new M[3]; a[n] = new M(1); var r = 0; foreach (var m in a) if (m == null) ++r; return r;", "new M[3]", TestName = "refused: one element given")]
  [TestCase("var a = new M[n]; if (n > 2) for (var i = 0; i < n; ++i) a[i] = new M(i); return a[0].V;", "new M[n]", TestName = "refused: given in one branch")]
  [TestCase("var r = new Ring<M>(2); return r.Length + n;", "new T[k]", TestName = "refused: a generic class over objects")]
  [TestCase("var a = new M[2]; var r = a[0] == null ? 1 : 0; a[0] = a[1] = new M(1); return r;", "new M[2]", TestName = "refused: read before it is given")]
  public void MissingElements_AreRefused(string body, string creation)
    => Assert.That(Refusal("public sealed class Ring<T> { readonly T[] _a; public Ring(int k) { _a = new T[k]; } public int Length => _a.Length; }", body), Does.Contain($"{creation}, an array of objects without its elements, which .NET fills with null"));

  /// <summary>Test design 4: what stays outside, by name.</summary>
  [TestCase("", "M[] a = new D[] { new D(1) }; return a[0].V;", "an array of D as an array of M, whose stores .NET checks", TestName = "refused: a derived array in a variable")]
  [TestCase("public class T { internal static int S(M[] a) => a.Length; }", "var d = new[] { new D(1) }; return T.S(d);", "an array of D as an array of M, whose stores .NET checks", TestName = "refused: a derived array as an argument")]
  [TestCase("", "var a = new[] { new M(1) }; var b = new[] { new M(2) }; Array.Copy(a, b, 1); return b[0].V;", "Array.Copy on an array of objects", TestName = "refused: Array.Copy")]
  [TestCase("", "var a = new[] { new M(1) }; Array.Fill(a, new M(3)); return a[0].V;", "on an array of objects", TestName = "refused: Array.Fill")]
  [TestCase("", "var a = new[] { new M(1) }; Array.Resize(ref a, 3); return a.Length;", "Array.Resize", TestName = "refused: Array.Resize")]
  [TestCase("", "var a = new M[2, 2]; a[0, 0] = new M(1); return a[0, 0].V;", "M[*,*]", TestName = "refused: two dimensions")]
  [TestCase("", "var a = new[] { new[] { new M(1) } }; return a[0][0].V;", "M[][]", TestName = "refused: rows of objects")]
  [TestCase("", "var a = new[] { new M(1) }; Span<M> s = a; return s[0].V;", "Span<M>", TestName = "refused: a span of objects")]
  [TestCase("public class T { internal static readonly M[] Table = { new M(5), new D(6) }; }", "return T.Table[n & 1].V;", "a static field of the type M[]", TestName = "refused: a static field")]
  [TestCase("", "var a = new Exception[] { new Exception(\"a\") }; return a.Length;", "Exception[]", TestName = "refused: exceptions of the library")]
  public void Use_IsRefused(string types, string body, string message) => Assert.That(Refusal(types, body), Does.Contain(message));

  private static string Refusal(string types, string body) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo(CSharpFrontend.Unsupported));
    return string.Join('\n', result.Diagnostics.Select(diagnostic => diagnostic.Message));
  }

}
