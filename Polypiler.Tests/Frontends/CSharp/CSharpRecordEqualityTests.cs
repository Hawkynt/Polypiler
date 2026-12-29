using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Records with a field the IR's record does not hold (#4406), against the C# compiler's build of the same source: made,
/// read and compared, and the comparisons that are refused by name.
/// </summary>
[TestFixture]
public sealed class CSharpRecordEqualityTests {

  private const string Entry = "public sealed record Entry(string Name, long Size) { public string? Note { get; init; } public string Path => \"/\" + this.Name; }";

  private static IrModule AgreesWithDotNet(string types, string body)
    => CSharpAgreement.AgreesWithDotNet($"\n#nullable enable annotations\n#pragma warning disable\n{types}", $"static int Sum(string s) {{ var h = s.Length; foreach (var c in s) h = h * 31 + c; return h; }} static int B(bool b) => b ? 1 : 0; public static int F(int n) {{ {body} }}");

  /// <summary>Test design 1: the entries of an archive.</summary>
  [TestCase("var e = new Entry(\"a\" + n, n); return Sum(e.Name + e.Path + e.Note) + (int)e.Size;")]
  [TestCase("var e = new Entry(\"a\", n) { Note = \"n\" + n }; return Sum(e.Name + e.Note);")]
  [TestCase("var l = new List<Entry>(); for (var i = 0; i < 3; ++i) l.Add(new Entry(\"e\" + i, i)); var s = 0; foreach (var e in l) if (e == new Entry(\"e\" + n, n)) s += Sum(e.Name); return s;")]
  [TestCase("return B(new Entry(\"a\", n) == new Entry(\"a\", 3)) + B(new Entry(\"a\", n) != new Entry(\"b\", n)) * 2 + B(new Entry(\"a\", n).Equals(new Entry(\"a\", 2))) * 4;")]
  [TestCase("return B(new Entry(\"a\", 1) { Note = n > 1 ? \"x\" : null } == new Entry(\"a\", 1) { Note = n > 2 ? \"x\" : null });")]
  public void Entry_IsMadeReadAndCompared(string body) => AgreesWithDotNet(Entry, body);

  /// <summary>Test design 2: every type of field, equal and not.</summary>
  [TestCase("public sealed record R(string A, int K);", "new R(\"a\" + n, 1)", "new R(\"a2\", 1)")]
  [TestCase("public sealed record R(string A, double K, float L);", "new R(\"a\", n == 2 ? double.NaN : n, 0f)", "new R(\"a\", double.NaN, -0f)")]
  [TestCase("public sealed record R(string A, int? K);", "new R(\"a\", n > 2 ? n : null)", "new R(\"a\", 3)")]
  [TestCase("public sealed record R(string A, int? K);", "new R(\"a\", n > 2 ? n : null)", "new R(\"a\", null)")]
  [TestCase("public sealed record R(string A, double? K);", "new R(\"a\", n > 2 ? double.NaN : null)", "new R(\"a\", double.NaN)")]
  [TestCase("public enum M { A, B, C } public sealed record R(string A, M K, bool L, char C);", "new R(\"a\", (M)n, n > 1, 'c')", "new R(\"a\", M.C, true, 'c')")]
  [TestCase("public record struct P(int X, int Y); public sealed record R(string A, P K);", "new R(\"a\", new P(n, 1))", "new R(\"a\", new P(2, 1))")]
  [TestCase("public sealed record Q(int X); public sealed record R(string A, Q K);", "new R(\"a\", new Q(n))", "new R(\"a\", new Q(2))")]
  [TestCase("public sealed class Q { public int X; } public sealed record R(string A, Q K);", "new R(\"a\", new Q())", "new R(\"a\", new Q())")]
  [TestCase("public sealed class Q { public int X; } public sealed record R(string A, Q? K);", "new R(\"a\", n > 2 ? new Q() : null)", "new R(\"a\", null)")]
  [TestCase("public enum M { A, B, C } public sealed record R(string A, M? K);", "new R(\"a\", n > 1 ? (M)n : null)", "new R(\"a\", M.C)")]
  [TestCase("public sealed record R(string A);", "new R(n > 1 ? \"a\" : \"b\")", "new R(\"a\")")]
  [TestCase("public enum M { A, B, C } public sealed record R(string A, List<M> K);", "new R(\"a\" + n, new List<M>())", "new R(\"a2\", new List<M>())")]
  [TestCase("public sealed record R(int? K, string A);", "new R(n > 1 ? n : null, \"a\")", "new R(2, \"a\")")]
  [TestCase("public enum M { A, B, C } public sealed record R(M? K, string A);", "new R(n > 1 ? (M)n : null, \"a\")", "new R(M.C, \"a\")")]
  [TestCase("public enum M { A, B, C } public sealed record R(M[] K, int[] L, string A);", "new R(null, null, \"a\" + n)", "new R(null, null, \"a2\")")]
  [TestCase("public sealed record R(int A, int K);", "new R(1, n)", "new R(1, 2)")]
  public void Field_IsCompared(string types, string left, string right) => AgreesWithDotNet(types, $"return B({left} == {right}) + B({left}.Equals({right})) * 2 + B({left} != {right}) * 4;");

  /// <summary>Test design 2: arrays and collections, which .NET compares by the reference.</summary>
  [TestCase("public sealed record R(List<string> L);", "var l = new List<string> { \"a\" }; var a = new R(l); var b = new R(n > 1 ? l : new List<string>()); return B(a == b) + a.L[0].Length * 2;")]
  [TestCase("public sealed record R(string A, byte[] D);", "byte[] d = [1, 2]; var a = new R(\"a\", d); var b = new R(\"a\", n > 1 ? d : [1, 2]); return B(a == b) + a.D[1] * 2;")]
  [TestCase("public sealed record R(byte[][] D);", "byte[][] d = [[1], [2]]; var a = new R(d); var b = new R(n > 1 ? d : [[1], [2]]); return B(a == b) + a.D[1][0] * 2;")]
  [TestCase("public sealed record R(bool[] D);", "bool[] d = [true, n > 1]; var r = new R(d); return B(r.D[1]) + B(r == new R(d)) * 2 + B(r == new R([true, true])) * 4;")]
  [TestCase("public sealed record Q(int X); public sealed record R(Dictionary<int, Q> D);", "var d = new Dictionary<int, Q> { [1] = new Q(n) }; var r = new R(d); return r.D[1].X;")]
  public void Field_IsComparedByReference(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 2: fields that are held and never compared.</summary>
  [TestCase("public sealed record R(Func<int, int> G);", "return new R(x => x + 1).G(n);")]
  [TestCase("public sealed record R((string, int) T);", "return new R((\"a\", n)).T.Item2;")]
  [TestCase("public record struct P(int X); public sealed record R(int Id, P? At);", "var r = new R(1, n > 1 ? new P(n) : null); return r.At.HasValue ? r.At.Value.X : -1;")]
  [TestCase("public sealed record R(ReadOnlyMemory<byte> M);", "return new R(new byte[] { 1, 2, 3 }).M.Length + n;")]
  public void Field_IsHeld(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 3: null on each side and on both, and the same object.</summary>
  [TestCase("Entry? a = n > 1 ? new Entry(\"a\", 1) : null; Entry? b = n > 2 ? new Entry(\"a\", 1) : null; return B(a == b) + B(a != b) * 2 + B(a == null) * 4 + B(null != b) * 8 + B(a is null) * 16;")]
  [TestCase("var a = new Entry(\"a\", n); var b = a; return B(a == b) + B(ReferenceEquals(a, b)) * 2 + B(ReferenceEquals(a, new Entry(\"a\", n))) * 4;")]
  [TestCase("Entry? a = n > 1 ? new Entry(\"a\", 1) : null; return B(a.Equals(null));")]
  public void Null_IsCompared(string body) => AgreesWithDotNet(Entry, body);

  /// <summary>Test design 4: records in records, also of their own type.</summary>
  [TestCase("public sealed record R(int K, Entry E);", "new R(1, new Entry(\"a\", n))", "new R(1, new Entry(\"a\", 2))")]
  [TestCase("public sealed record S(R T); public sealed record R(int K, Entry E);", "new S(new R(1, new Entry(\"a\", n)))", "new S(new R(1, new Entry(\"a\", 2)))")]
  [TestCase("public sealed record R(string K, R? Next);", "new R(\"a\", n > 1 ? new R(\"b\", null) : null)", "new R(\"a\", new R(\"b\", null))")]
  [TestCase("internal sealed record R(int K, Q? Q); internal sealed record Q(string T, R? R);", "new R(1, new Q(\"q\" + n, new R(2, null)))", "new R(1, new Q(\"q2\", new R(2, null)))")]
  public void Record_InARecord(string types, string left, string right) => AgreesWithDotNet(Entry + types, $"return B({left} == {right}) + B({left} != {right}) * 2;");

  /// <summary>Test design 4: a record that writes its own <c>Equals</c>, which its operators call.</summary>
  [TestCase("public sealed record R(int A, int K) { public bool Equals(R? other) => other is not null && this.K == other.K; }")]
  [TestCase("public sealed record R(string A, int K) { public bool Equals(R? other) => other is not null && this.K == other.K; }")]
  public void Record_WithAnEqualsOfItsOwn(string types) => AgreesWithDotNet(types, "return B(new R(A(1), n) == new R(A(2), 2)) + B(new R(A(1), n).Equals(new R(A(2), 3))) * 2;".Replace("A(1)", types.Contains("int A") ? "1" : "\"a\"").Replace("A(2)", types.Contains("int A") ? "2" : "\"b\""));

  /// <summary>Test design 5: a null through a positional parameter, and through a property of a positional record.</summary>
  [TestCase("var e = new Entry(n > 1 ? \"a\" : null, 1); return Sum(\"<\" + e.Name + e.Path);")]
  [TestCase("string? s = null; if (n > 1) s = \"a\"; var e = new Entry(s, 1); var t = e.Name; return Sum(\"<\" + t) + B(e.Name == null) + B(string.IsNullOrEmpty(e.Name)) * 2;")]
  [TestCase("var e = new Entry(\"a\", 1); return Sum(\"<\" + e.Note) + B(e.Note is null);")]
  public void Null_ThroughARecord(string body) => AgreesWithDotNet(Entry, body);

  /// <summary>Test design 6: only the record that needs it is a class; it names its equality for its callers, and one no target could compare names none.</summary>
  [Test]
  public void Record_OfNumbersStaysOne() {
    var module = AgreesWithDotNet(Entry + " public sealed record P(int X, int[] Y); public sealed record L(List<string> T); internal sealed record I(string T);", "return new P(n, [1]).X + new L([]).T.Count + new I(\"i\").T.Length;");
    var types = module.Types.OfType<IrClassType>().ToDictionary(type => type.Name);
    Assert.Multiple(() => {
      Assert.That(types["P"].IsRecord, Is.True);
      Assert.That(types["Entry"].IsRecord, Is.False);
      Assert.That(types["Entry"].Equality, Is.EqualTo("Entry_Equals"));
      Assert.That(types["Entry"].EqualityFields.Select(field => field.Name), Is.EqualTo(new[] { "Name", "Size", "Note" }));
      Assert.That(types["P"].Equality, Is.Null);
      Assert.That(types["L"].Equality, Is.Null);
      Assert.That(types["I"].Equality, Is.Null);
      Assert.That(module.Functions.Select(function => function.Name).Where(name => name.EndsWith("_Equals")), Is.EqualTo(new[] { "Entry_Equals" }));
    });
  }

  /// <summary>Test design 7: comparisons that are refused.</summary>
  [TestCase("var l = new List<Entry>(); return B(l.Contains(new Entry(\"a\", n)));", "Contains of Entry, which compares by a function of its own")]
  [TestCase("var l = new List<Entry>(); return l.IndexOf(new Entry(\"a\", n));", "IndexOf of Entry, which compares by a function of its own")]
  [TestCase("var l = new Dictionary<Entry, int>(); return l.Count;", "a key that is Entry, which compares by a function of its own")]
  [TestCase("var l = new HashSet<Entry>(); return l.Count;", "a key that is Entry, which compares by a function of its own")]
  [TestCase("return B(EqualityComparer<Entry>.Default.Equals(new Entry(\"a\", n), new Entry(\"a\", n)));", "EqualityComparer.Equals on Entry, which compares by a function of its own")]
  [TestCase("return B(new G(x => x) == new G(x => x));", "the equality of G, whose field T has the type fn(i32) -> i32")]
  [TestCase("return B(new H(new G(x => x)) != null) + B(new H(new G(x => x)) == new H(new G(x => x)));", "the equality of G, whose field T has the type fn(i32) -> i32")]
  [TestCase("return B(new T((\"a\", n)) == new T((\"a\", n)));", "the equality of T, whose field V has the type Tuple_str_i32")]
  [TestCase("return B(new N(\"a\", new C()) == new N(\"a\", new C()));", "the equality of N, whose field V has the type I")]
  [TestCase("return B(new D(\"a\", default) == new D(\"a\", default));", "the equality of D, whose field V has the type S")]
  [TestCase("return B(new W(\"a\", default).Equals(new W(\"a\", default)));", "the equality of W, whose field V has the type DateTime")]
  [TestCase("return B(new X(\"a\", new Z(default)) == new X(\"a\", new Z(default)));", "the equality of X, whose field V has the type Z")]
  public void Comparison_IsRefused(string body, string construct) => CSharpAgreement.IsRefused(
    Entry.Replace("?", "") + " public sealed record G(Func<int, int> T); public sealed record H(G V); public sealed record T((string, int) V); public interface I { } public sealed class C : I { } public sealed record N(string A, I V); public struct S { public int X; } public sealed record D(string A, S V); public sealed record W(string A, DateTime V); public sealed record Z(DateTime V); public sealed record X(string A, Z V);",
    $"static int B(bool b) => b ? 1 : 0; public static int F(int n) {{ {body} }}", construct);

}
