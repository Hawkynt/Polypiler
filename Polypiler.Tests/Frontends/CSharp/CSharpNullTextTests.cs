using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Strings that may be null (#4346): what the module computes against the C# compiler's build of the same source, where
/// a null is written as the empty text and where nothing is added, and the refusal of the places that take no null.
/// </summary>
[TestFixture]
public sealed class CSharpNullTextTests {

  private const string Entry = "class E { public string? Name { get; set; } public string Note; public int K; public string Text() => \"<\" + Name + \"|\" + Note + \">\"; }";

  private static string Snippet(string types, string members)
    => $"using System; using System.Collections.Generic;\n#nullable enable annotations\n#pragma warning disable CS0169, CS0414, CS0649, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8625\n{types} public static class Snippet {{ static int Sum(string s) {{ var h = s.Length; foreach (var c in s) h = h * 31 + c; return h; }} static string? Maybe(int n) => n > 2 ? \"m\" + n : n == 1 ? \"\" : null; {members} }}";

  private static IrModule AgreesWithDotNet(string types, string members) {
    var source = Snippet(types, members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in new[] { 0, 1, 2, 5, -3 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static void IsRefused(string types, string members, string reason) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(types, members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(reason));
  }

  /// <summary>The tests for null in the functions of a module, but those of the snippet's own helpers.</summary>
  private static int Tests(IrModule module, string function = "F") => IrTree.Nodes(module.Functions.Single(made => made.Name == function).Body).OfType<IrIsNull>().Count();

  /// <summary>Test design 1: an entry of an archive.</summary>
  [Test]
  public void Entry_StartsWithoutItsTexts() => AgreesWithDotNet(
    "sealed class Entry { public string FileName { get; init; } public string? Comment { get; init; } public long Size { get; init; } string _path; public void Under(string folder) => _path = folder + \"/\" + FileName; public string Path => _path ?? FileName; }",
    "public static int F(int n) { var a = new Entry { FileName = \"f\" + n, Size = n }; var b = new Entry { Comment = \"c\" }; if (n > 1) a.Under(\"d\"); return Sum(a.Path) + Sum($\"{a.Comment}{b.Comment}{b.FileName}\") * 3 + (b.Path == null ? 7 : 0) + (int)a.Size; }");

  /// <summary>A target sees by the store that the field may be null; one that every constructor assigns, or that has an initializer, has none.</summary>
  [Test]
  public void Field_IsGivenItsNullWhenTheObjectIsMade() {
    var module = AgreesWithDotNet("class E { public string A; public string B = \"b\"; public readonly string C; public E(int n) { C = \"c\" + n; } }", "public static int F(int n) { var e = new E(n); return Sum(e.A + e.B + e.C); }");
    Assert.That(module.Functions.Single(function => function.Name.Contains("ctor")).Body.Statements.OfType<IrFieldStore>().Where(store => store.Value is IrNull).Select(store => store.Field.Name), Is.EqualTo(new[] { "A" }));
  }

  /// <summary>Test design 2: where a null comes from.</summary>
  [TestCase("var e = new E(); return Sum(e.Text());")]
  [TestCase("var e = new E(); e.Name = \"n\" + n; return Sum(e.Text());")]
  [TestCase("string? s = null; if (n > 1) s = \"x\"; return Sum(\"a\" + s);")]
  [TestCase("string? s = default; if (n > 1) s = \"x\"; return Sum(\"a\" + s);")]
  [TestCase("var s = default(string); if (n > 1) s = \"x\"; return Sum(\"a\" + s);")]
  [TestCase("E? e = null; if (n > 1) e = new E { Name = \"x\" }; return Sum(\"a\" + e?.Name);")]
  [TestCase("return Sum(\"a\" + G() + G(\"g\"));")]
  [TestCase("const string? None = null; string? s = None; if (n > 1) s = \"x\"; return Sum(\"a\" + s);")]
  public void Null_ComesFrom(string body) => AgreesWithDotNet(Entry, $"static string G(string? s = null) => \"g\" + s; public static int F(int n) {{ {body} }}");

  /// <summary>Test design 3: each way a null goes on, joined at its end.</summary>
  [TestCase("var s = Maybe(n); var t = s; return Sum(\"a\" + t);")]
  [TestCase("return Sum(\"a\" + Again(Maybe(n)));")]
  [TestCase("return Sum(\"a\" + (n > 3 ? \"x\" : Maybe(n)));")]
  [TestCase("return Sum(\"a\" + (n > 3 ? Maybe(n) : \"y\"));")]
  [TestCase("return Sum(\"a\" + n switch { 0 => Maybe(n), 1 => \"q\", _ => Maybe(5) });")]
  [TestCase("string s; return Sum(\"a\" + (s = Maybe(n)) + s);")]
  [TestCase("string? s = null; return Sum(\"a\" + (s ??= Maybe(n)) + s);")]
  [TestCase("return Sum(\"a\" + (Maybe(n) ?? Maybe(n + 2)));")]
  [TestCase("return Sum(\"a\" + Maybe(n)!);")]
  [TestCase("var e = new E { Note = Maybe(n) }; return Sum(e.Text());")]
  [TestCase("var e = new E(); e.Name = e.Note = Maybe(n); return Sum(e.Text());")]
  [TestCase("var w = new W(Maybe(n)); return Sum(w.Text() + w.Kept);")]
  [TestCase("var w = new W(\"w\"); w.Kept = Maybe(n); return Sum(w.Text() + w.Kept);")]
  [TestCase("string Local(string? t) { return t; } return Sum(\"a\" + Local(Maybe(n)));")]
  [TestCase("Func<int, string> f = k => Maybe(k); return Sum(\"a\" + f(n));")]
  [TestCase("Func<int, string> f = Maybe; return Sum(\"a\" + f(n));")]
  [TestCase("I i = n > 3 ? new A() : null; if (n <= 3) i = new B(); return Sum(\"a\" + i.Get(n));")]
  [TestCase("return Sum(\"a\" + new A().Get(n) + new B().Get(n));")]
  [TestCase("V v = n > 0 ? new V() : new U(); return Sum(\"a\" + v.Get(n));")]
  public void Null_GoesOn(string body) => AgreesWithDotNet(
    Entry + " class W(string? s) { public string? Kept { get { return _k; } set { _k = \"k\" + value; if (value == null) _k = value; } } string? _k; public string Text() => \"w\" + s; } interface I { string? Get(int n); } class A : I { public string? Get(int n) => \"a\"; } class B : I { public string? Get(int n) => n > 1 ? \"b\" : null; } class V { public virtual string? Get(int n) => \"v\"; } class U : V { public override string? Get(int n) => null; }",
    $"static string? Again(string? s) => s; public static int F(int n) {{ {body} }}");

  /// <summary>Test design 3: state of the module and of a class, an indexer, a deconstruction.</summary>
  [TestCase("_last = Maybe(n); return Sum(\"a\" + _last);")]
  [TestCase("var a = \"a\" + _last; _last = \"b\"; a += _last; _last = null; return Sum(a + _last) + n;")]
  [TestCase("var s = \"a\" + S.Kept; S.Kept = Maybe(n); var t = s + S.Kept; S.Kept = null; return Sum(t);")]
  [TestCase("var x = new X(); x[1] = Maybe(n); return Sum(\"a\" + x[1] + x[0]);")]
  [TestCase("var (s, k) = (\"s\" + n, n); return Sum(\"a\" + s + new X()[k]);")]
  public void Null_InState(string body) => AgreesWithDotNet(
    "class S { public static string? Kept { get; set; } = null; } class X { string? _a, _b; public string? this[int i] { get => i == 1 ? _a : _b; set { if (i == 1) _a = value; else _b = value; } } }",
    $"static string? _last = null; public static int F(int n) {{ {body} }}");

  /// <summary>Test design 3: the key of an indexer, the value of a replaceable property, an operator and a conversion that give a string.</summary>
  [TestCase("class X { int _n; public string this[string? key] { get => \"k\" + key; set => _n += (\"s\" + key + value).Length; } public int N => _n; }", "var x = new X(); x[Maybe(n)] = Maybe(n + 1); return Sum(x[Maybe(n)]) + x.N;")]
  [TestCase("struct Q { public int A; public static string? operator +(Q q, int n) => n > 2 ? null : \"q\"; }", "return Sum(\"a\" + (new Q { A = 1 } + n));")]
  [TestCase("struct Q { public int A; public static implicit operator string?(Q q) => q.A > 2 ? null : \"q\"; }", "string? s = new Q { A = n }; return Sum(\"a\" + s);")]
  [TestCase("", "return Sum(\"a\" + (string?)Maybe(n));")]
  [TestCase("struct Q { public int A; public static string? operator -(Q q) => q.A > 2 ? null : \"q\"; }", "return Sum(\"a\" + -new Q { A = n });")]
  [TestCase("delegate string D(string? s);", "D f = t => \"f\" + t; return Sum(f(Maybe(n)));")]
  [TestCase("delegate string? D(int n);", "D f = k => k > 2 ? null : \"d\"; return Sum(\"a\" + f(n));")]
  [TestCase("class C { public string? T; public C(string? t) => T = t; public C() : this(null) { } }", "return Sum(\"a\" + new C().T + new C(\"t\").T);")]
  public void Null_ThroughMembers(string types, string body) => AgreesWithDotNet(types, $"public static int F(int n) {{ {body} }}");

  /// <summary>Test design 3: a variable handed on by reference.</summary>
  [TestCase("static void Fill(int n, out string? s) { s = Maybe(n); }", "Fill(n, out var s); return Sum(\"a\" + s);")]
  [TestCase("static void Fill(int n, out string? s) { s = Maybe(n); }", "string s = \"\"; Fill(n, out s); return Sum(\"a\" + s);")]
  [TestCase("static void Fill(int n, ref string? s) { s = \"r\" + s; if (n > 3) s = null; }", "string? s = Maybe(n); Fill(n, ref s); return Sum(\"a\" + s);")]
  public void Null_ByReference(string method, string body) => AgreesWithDotNet("", $"{method} public static int F(int n) {{ {body} }}");

  /// <summary>Test design 4: what is asked of a string, with null, the empty text, white space and a text.</summary>
  [TestCase("s == null")]
  [TestCase("null != s")]
  [TestCase("s is null")]
  [TestCase("s is not null")]
  [TestCase("s == \"\"")]
  [TestCase("s != t")]
  [TestCase("string.Equals(s, t)")]
  [TestCase("s is \"\"")]
  [TestCase("s is { Length: > 0 }")]
  [TestCase("string.IsNullOrEmpty(s)")]
  [TestCase("string.IsNullOrWhiteSpace(s)")]
  [TestCase("(s?.Length ?? -1) > 0")]
  [TestCase("(s ?? \"zz\").Length == 2")]
  public void Text_IsAsked(string test)
    => AgreesWithDotNet("", $"static int One(string? s, string? t) => {test} ? 1 : 0; public static int F(int n) => One(null, null) + 2 * One(\"\", null) + 4 * One(\" \", \" \") + 8 * One(\"ab\", null) + 16 * One(null, \"\") + n;");

  /// <summary>Test design 4: each way of joining.</summary>
  [TestCase("s + t + s")]
  [TestCase("s + 'c' + 5")]
  [TestCase("$\"{s}-{t}\"")]
  [TestCase("$\"{s}\"")]
  [TestCase("string.Concat(s, t)")]
  [TestCase("string.Concat(s, 5, t)")]
  [TestCase("string.Concat(s, t, s, t, s)")]
  [TestCase("string.Join(\", \", s, t, s)")]
  [TestCase("string.Join(s, \"x\", t)")]
  public void Text_IsJoined(string joined)
    => AgreesWithDotNet("", $"static int One(string? s, string? t) => Sum({joined}); public static int F(int n) => One(null, null) + 2 * One(\"\", null) + 4 * One(\" \", \"b\") + 8 * One(null, \"x\") + n;");

  [Test]
  public void Text_IsAddedTo()
    => AgreesWithDotNet(Entry, "public static int F(int n) { var e = new E(); e.Name += e.Note; var a = e.Name == null ? 5 : Sum(e.Name); e.Name += \"x\" + n; string? s = Maybe(n); s += e.Name; s += e.Note; return a + Sum(e.Name) + Sum(s); }");

  /// <summary>Test design 4: a string that may be null where it is matched, read from or dropped.</summary>
  [TestCase("switch (s) { case \"m0\": return 1; case \"\": return 2; default: return 3; }")]
  [TestCase("return s switch { \"m0\" => 1, \"\" => 2, _ => 3 };")]
  [TestCase("return s[^1] + 0;")]
  [TestCase("return Sum(s[1..]);")]
  [TestCase("var k = 0; foreach (var c in s) k += c; return k;")]
  [TestCase("Maybe(n); return nameof(s).Length;")]
  [TestCase("return new E { Name = s } is { Name: \"m0\" } ? 1 : 2;")]
  [TestCase("return string.Equals(s, \"m0\") ? 1 : 2;")]
  [TestCase("var k = default(int); return k + Sum(\"a\" + s);")]
  [TestCase("string t; int k; (t, k) = (\"t\", n); return Sum(t + s) + k;")]
  public void Text_IsRead(string body) => AgreesWithDotNet(Entry, $"public static int F(int n) {{ var s = Maybe(n); {body} }}");

  /// <summary>Test design 2: an origin is found where the sources hold no other.</summary>
  [TestCase("static string Of(int n) => n > 2 ? default(string) : \"o\";")]
  [TestCase("static string Of(int n) => n > 2 ? default : \"o\";")]
  [TestCase("static string Of(int n) { var e = new C(); if (n > 2) e = default(C); return e?.T; }")]
  public void Null_HasOneOrigin(string method) {
    var source = $"class C {{ public string T = \"o\"; }} public static class S {{ {method} public static int F(int n) => (\"a\" + Of(n)).Length; }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(Tests(module), Is.EqualTo(1));
    foreach (var (argument, length) in new[] { (2, 2), (3, 1) })
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [argument])), Is.EqualTo(length.ToString()));
  }

  /// <summary>Test design 6: a member of a null throws.</summary>
  [TestCase("s.Length")]
  [TestCase("s[0] + 0")]
  [TestCase("s.Trim().Length")]
  [TestCase("s.IndexOf('m')")]
  [TestCase("Sum(s)")]
  public void Member_OfNull(string value) => AgreesWithDotNet("", $"public static int F(int n) {{ var s = Maybe(n == 1 ? 3 : n); return {value}; }}");

  [Test]
  public void Guard_ThrowsForNull()
    => AgreesWithDotNet("", "static int G(string? text) { ArgumentNullException.ThrowIfNull(text); return Sum(\"g\" + text); } public static int F(int n) { try { return G(Maybe(n)); } catch (ArgumentException) { return -7; } }");

  /// <summary>Test design 5: nothing is added where no null arrives, neither without an origin nor beside one.</summary>
  [Test]
  public void Text_ThatNoNullReaches_IsJoinedAsItIs() {
    Assert.That(Tests(AgreesWithDotNet("class E { public string Name = \"e\"; }", "public static int F(int n) { var e = new E(); var s = \"t\" + n; return Sum(e.Name + s + $\"{s}\"); }")), Is.Zero);
    Assert.That(Tests(AgreesWithDotNet(Entry, "public static int F(int n) { var s = \"t\" + n; var t = s; if (n > 1) t = \"u\"; return Sum(new E().Text()) + Sum(s + t); }")), Is.Zero);
    Assert.That(Tests(AgreesWithDotNet(Entry, "public static int F(int n) { var s = \"t\" + n; return Sum(s + new E().Name); }")), Is.EqualTo(1));
  }

  /// <summary>Test design 5: the caveat that nothing of the module is null stands where IsNullOrEmpty finds none alone.</summary>
  [TestCase("\"t\" + n", true)]
  [TestCase("Maybe(n)", false)]
  public void Caveat_OfTheEmptyText(string text, bool has)
    => Assert.That(AgreesWithDotNet("", $"public static int F(int n) {{ var s = {text}; return string.IsNullOrEmpty(s) ? 1 : 2; }}").Caveats.Contains(CSharpFrontend.NullText), Is.EqualTo(has));

  /// <summary>Test design 7: the places that take no null.</summary>
  [TestCase("var l = new List<string>(); l.Add(Maybe(n)); return n;", "a string that may be null as the argument item of System.Collections.Generic.List<T>.Add")]
  [TestCase("var d = new Dictionary<string, int>(); d[Maybe(n)] = 1; return n;", "a string that may be null as the argument key")]
  [TestCase("var a = new[] { \"a\", Maybe(n) }; return n;", "a string that may be null in ArrayInitializerExpression")]
  [TestCase("var a = new string[] { \"a\" }; a[0] = Maybe(n); return n;", "a string that may be null in a place that is no field, property or variable")]
  [TestCase("(string, int) t = (Maybe(n), 1); return n;", "a string that may be null in TupleExpression")]
  [TestCase("string s; int k; (s, k) = (Maybe(n), 1); return k;", "a string that may be null in TupleExpression")]
  [TestCase("object o = Maybe(n); return n;", "a string that may be null as object")]
  [TestCase("return \"abc\".StartsWith(Maybe(n), StringComparison.Ordinal) ? 1 : 2;", "a string that may be null as the argument value of string.StartsWith")]
  [TestCase("return Maybe(n).Equals(\"a\") ? 1 : 2;", "a string that may be null whose Equals is called")]
  [TestCase("return int.Parse(Maybe(n));", "a string that may be null as the argument s of int.Parse")]
  [TestCase("throw new InvalidOperationException(Maybe(n));", "a string that may be null as the argument message")]
  [TestCase("throw new InvalidOperationException(null);", "a string that may be null as the argument message")]
  [TestCase("throw new ArgumentException(null);", "a string that may be null as the argument message")]
  [TestCase("throw new ArgumentException(Maybe(n));", "a string that may be null as the argument message")]
  [TestCase("return Id(Maybe(n)).Length;", "a string that may be null as the argument t of Snippet.Id")]
  [TestCase("return Count(\"a\", Maybe(n));", "a string that may be null as the argument all of Snippet.Count")]
  [TestCase("Func<string, int> f = Sum; return f(Maybe(n));", "a string that may be null as the argument arg of System.Func")]
  [TestCase("return Later(n).Result.Length;", "a string that may be null as the result of a function that is async or an iterator")]
  [TestCase("var d = new Dictionary<string, string> { [\"a\"] = Maybe(n) }; return n;", "a string that may be null in a place that is no field, property or variable")]
  [TestCase("return Maybe(n) is var t ? Sum(t + \"t\") : n;", "VarPattern")]
  [TestCase("foreach (var s in All(n)) return Sum(s); return n;", "a string that may be null")]
  [TestCase("return default(P) + Maybe(n);", "a string that may be null as an operand of the operator op_Addition")]
  public void Place_TakesNoNull(string body, string reason)
    => IsRefused("struct P { public int A; public static int operator +(P p, string? s) => p.A; }", $"static T Id<T>(T t) => t; static int Count(params string[] all) => all.Length; static async System.Threading.Tasks.Task<string> Later(int n) => Maybe(n); static IEnumerable<string> All(int n) {{ yield return \"a\"; yield return Maybe(n); }} public static int F(int n) {{ {body} }}", reason);

  /// <summary>Test design 7: a refusal names the file it stands in.</summary>
  [Test]
  public void Place_IsNamedInItsFile() {
    var result = CSharpFrontend.Import([
      new("A.cs", "public static class A { public static int F(int n) => n; }"),
      new("B.cs", "public static class B { public static int G(int n) { var l = new System.Collections.Generic.List<string>(); l.Add(null); return l.Count; } }"),
      new("C.cs", "public static class C { public static int H(int n) => n; }")
    ]);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.One.StartsWith("B.cs(1,").And.One.Contains("a string that may be null as the argument item"));
  }

  /// <summary>Test design 7: the default of a type parameter stays refused for a string.</summary>
  [TestCase("default")]
  [TestCase("default(T)")]
  [TestCase("Same<T>(default)")]
  public void DefaultOfATypeParameter_IsRefusedForAString(string value)
    => IsRefused("", $"static T Same<T>(T t) => t; static T None<T>() => {value}; public static int F(int n) => (\"a\" + None<string>()).Length;", "default of the type str, which is null");

  /// <summary>A place in a tuple on the left that holds a null may be given a string there.</summary>
  [Test]
  public void Field_IsGivenAStringInATuple()
    => AgreesWithDotNet(Entry, "public static int F(int n) { var e = new E(); if (n > 1) (e.Name, e.K) = (\"t\" + n, n); return Sum(e.Text()) + e.K; }");

}
