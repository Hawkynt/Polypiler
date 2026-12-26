using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// String members of classes (#3616): what the module computes against the C# compiler's build of the same
/// source, and the refusal of a field that may be null when it is read.
/// </summary>
[TestFixture]
public sealed class CSharpStringFieldTests {

  /// <summary>The constructor bodies below are of this class, whose method and computed property read the field.</summary>
  private const string Entry = "class E { readonly string _s; int _k; static int Seen(E e) => e._s.Length; int Size() => _s.Length; int Twice => _s.Length * 2; ";

  private static string Snippet(string types, string body)
    => $"using System; using System.Collections.Generic;\n#nullable enable annotations\n#pragma warning disable CS0169, CS0414, CS0649, CS8600, CS8602, CS8603, CS8618, CS8625\n{types} public static class Snippet {{ static int Sum(string s) {{ var h = s.Length; foreach (var c in s) h = h * 31 + c; return h; }} public static int F(int n) {{ {body} }} }}";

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

  private static void IsRefused(string types, string body, string reason) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(types, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(reason));
  }

  /// <summary>Test design 1: each kind of member.</summary>
  [TestCase("class E { public string Id => \"BB_Lzf\"; }", "return Sum(new E().Id) + n;")]
  [TestCase("class E { int _n; public string Text { get { return \"n\" + _n; } set { _n = value.Length; } } }", "var e = new E(); e.Text = n > 2 ? \"long\" : \"s\"; return Sum(e.Text);")]
  [TestCase("interface I { string Id { get; } } class A : I { public string Id => \"a\"; } class B : I { public string Id => \"bb\"; }", "I i = n > 2 ? new A() : null; if (n <= 2) i = new B(); return Sum(i.Id);")]
  [TestCase("record R(int A) { public string Text => \"r\" + A; }", "return Sum(new R(n).Text);")]
  [TestCase("class E { static string _last = \"none\"; static readonly string Dot = \".\"; public string Next(string s) { var r = _last + Dot; _last = s; return r; } }", "var e = new E(); return Sum(e.Next(\"x\" + n)) * 7 + Sum(e.Next(\"none\")) * 3 + Sum(e.Next(\"none\"));")]
  [TestCase("record R(int A) { static string _dot = \".\"; public string Text { get { return _dot + A; } } }", "return Sum(new R(n).Text);")]
  [TestCase("class E { public string Name = \"none\"; }", "return Sum(new E().Name) + n;")]
  [TestCase("class E { public string Name { get; set; } = string.Empty; public string? Note { get; init; } = \"n\"; }", "var e = new E { Note = \"o\" + n }; return Sum(new E().Name) + Sum(new E().Note) + Sum(e.Note);")]
  [TestCase("class E(string name) { public string Path => \"/\" + name; }", "return Sum(new E(\"x\" + n).Path);")]
  [TestCase("class E(string name) { public string Name { get; } = name + \"!\"; }", "return Sum(new E(\"x\" + n).Name);")]
  public void Member_HoldsItsString(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 2: each use of a field.</summary>
  [TestCase("e.Name += n; e.Name += 'c'; return Sum(e.Name);")]
  [TestCase("return e.Name == \"none\" ? 1 : 2;")]
  [TestCase("var f = e; f.Name = \"f\"; return Sum(e.Name) + Sum($\"<{e.Name}{n}>\");")]
  [TestCase("e.Set(\"a\"); e.Name = e.Name + e.Name; return e.Name.Length * 100 + e.Name[0];")]
  [TestCase("e.Name = (n > 2 ? e.Name : \"y\") ?? \"z\"; return Sum(e.Name);")]
  [TestCase("e = null; return e.Name.Length;")]
  public void Field_IsUsed(string body) => AgreesWithDotNet("class E { public string Name = \"none\"; public void Set(string s) => Name = s; }", $"var e = new E(); {body}");

  /// <summary>Test design 3 and 4: the constructor assigns the field before anything reads it.</summary>
  [TestCase("public E(int n) { _s = \"s\" + n; }")]
  [TestCase("public E(int n) => this._s = \"s\" + n;")]
  [TestCase("public E(int n) => (_s, _k) = (\"s\" + n, n);")]
  [TestCase("public E(int n) { if (n < 0) throw new ArgumentException(\"n\"); _k = n; this._k += 1; _s = \"s\" + _k; _k = Size() + Twice + Seen(this); }")]
  [TestCase("public E(int n) : this(\"t\", n) { _k += Size(); } E(string s, int n) { _s = s + n; }")]
  [TestCase("public E(int n) { _s = \"a\"; _s = _s + n; return; }")]
  [TestCase("public E(int n) { var o = new int[] { n }; foreach (var x in o) _k += x; _s = \"s\" + _k; }")]
  [TestCase("public E(int n) { var a = new int[2]; a[0] = n; var o = new P(); o.V = n; _k = o.Get() + a[0] + n.CompareTo(2); _s = \"s\" + _k; }")]
  [TestCase("public E(int n) { int a; (a, _k) = (n, 2); string t; (t, _s) = (\"t\", \"s\" + a); _k += t.Length; }")]
  public void Constructor_AssignsTheField(string constructor) => AgreesWithDotNet($"class P {{ public int V; public int Get() => V * 2; }} {Entry}{constructor} public int G() => Size() * 1000 + _k; }}", "return new E(n).G();");

  /// <summary>Test design 4 and 5: something may read the field while it is null, or nothing assigns it.</summary>
  [TestCase("public E(int n) { }")]
  [TestCase("")]
  [TestCase("public E() { } public E(int n) { _s = \"s\"; }")]
  [TestCase("public E(int n) { if (n > 2) _s = \"s\"; }")]
  [TestCase("public E(int n) { _k = Size(); _s = \"s\"; }")]
  [TestCase("public E(int n) { _k = this.Size(); _s = \"s\"; }")]
  [TestCase("public E(int n) { _k = Twice; _s = \"s\"; }")]
  [TestCase("public E(int n) { _k = Seen(this); _s = \"s\"; }")]
  [TestCase("public E(int n) { _s = \"s\" + _s; }")]
  [TestCase("public E(int n) { _s = \"s\" + Size(); }")]
  [TestCase("public E(int n) { _s += \"s\"; }")]
  [TestCase("public E(int n) { if (n > 2) return; _s = \"s\"; }")]
  [TestCase("public E(int n) { if (n > 2) goto end; _s = \"s\"; end: _k = 1; }")]
  [TestCase("public E(int n) { (_k, _s) = (Size(), \"s\"); }")]
  [TestCase("public E(int n) { Func<int> f = () => _s.Length; _k = f(); _s = \"s\"; }")]
  [TestCase("public E(int n) { _k = Later(); _s = \"s\"; int Later() => _s.Length; }")]
  [TestCase("public E(int n) { _k = this.Early(); _s = \"s\"; }")]
  public void Constructor_LeavesTheFieldNull(string constructor)
    => IsRefused($"{Entry}{constructor} }} static class X {{ public static int Early(this object o) => 1; }}", "return n;", "a string field that may be null, _s");

  /// <summary>Test design 5: the other members and values that stay refused.</summary>
  [TestCase("class E { public string? Note { get; set; } }", "return n;", "a string field that may be null, Note")]
  [TestCase("class E(int k) { public string Name { get; set; } public int K => k; }", "return n;", "a string field that may be null, Name")]
  [TestCase("class E { public string A = \"\", B; }", "return n;", "a string field that may be null, B")]
  [TestCase("class E { public string A = null; }", "return n;", "null of the type string")]
  [TestCase("class E { static string _a; public int G() => _a.Length; }", "return n;", "a string field without an initializer, _a")]
  [TestCase("record R(string A);", "return n;", "a field of the type str")]
  [TestCase("record R(int A) { public string B { get; init; } = \"\"; }", "return n;", "a field of the type str")]
  [TestCase("class E { public string A = \"\"; }", "E e = n > 2 ? new E() : null; var s = e?.A; return n;", "?. of the type str")]
  public void Member_IsRefused(string types, string body, string reason) => IsRefused(types, body, reason);

  /// <summary>Test design 6: a generic class that holds strings, and derived classes.</summary>
  [TestCase("class Box<T> { readonly T _v; public Box(T v) { _v = v; } public T Get() => _v; }", "var b = new Box<string>(\"b\" + n); return Sum(b.Get());")]
  [TestCase("class A { internal string S = \"a\"; } class B : A { string _t = \"t\"; public B(int n) { S += n; } public string G() => S + _t; }", "return Sum(new B(n).G());")]
  [TestCase("abstract class A { public readonly string S; protected A(string s) { S = s; } } class B : A { readonly string _t; public B(int n) : base(\"b\" + n) { _t = S + \"t\"; } public string G() => S + _t; }", "return Sum(new B(n).G());")]
  public void Class_OfAHierarchyOrGeneric(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 4: a method of the base class may reach the field too, a field of it does not.</summary>
  [Test]
  public void BaseMember_InFrontOfTheAssignment() {
    const string types = "class A {{ public int K = 3; public int M() => K; }} class B : A {{ readonly string _s; int _k; public B(int n) {{ _k = {0}; _s = \"s\" + n; }} public string G() => _s + _k; }}";
    AgreesWithDotNet(string.Format(types, "K + this.K + base.K"), "return Sum(new B(n).G());");
    IsRefused(string.Format(types, "base.M()"), "return Sum(new B(n).G());", "a string field that may be null, _s");
    IsRefused(string.Format(types, "M()"), "return Sum(new B(n).G());", "a string field that may be null, _s");
  }

  [Test]
  public void GenericField_ThatIsNullForStringsAlone_IsRefusedForThem() {
    const string box = "class Box<T> { T _v; public void Set(T v) { _v = v; } public T Get() => _v; }";
    AgreesWithDotNet(box, "var b = new Box<int>(); b.Set(n); return b.Get();");
    IsRefused(box, "var b = new Box<string>(); b.Set(\"b\"); return b.Get().Length + n;", "a string field that may be null, _v");
  }

  /// <summary>An object a base constructor hands on could be read by an override before the derived constructor assigns the field.</summary>
  [TestCase("abstract class A { protected A() { G(); } public abstract int G(); }", "a virtual call on 'this' during construction")]
  [TestCase("abstract class A { protected A() { H.Call(this); } public abstract int G(); } static class H { public static int Call(A a) => a.G(); }", "a virtual call on 'this' during construction")]
  public void BaseConstructor_ThatReachesAnOverride_IsRefused(string types, string reason)
    => IsRefused($"{types} class B : A {{ readonly string _s; public B() {{ _s = \"s\"; }} public override int G() => _s.Length; }}", "return new B().G() + n;", reason);

}
