using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Constant tables of tuples, <c>static readonly (int A, int B)[]</c> (#3115): one constant per element
/// that is read. Held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpTupleTableTests {

  private const string Table = "private static readonly (int A, byte B)[] T = [(10, 1), (-20, 2), (30, 255)]; ";

  private static string Source(string members, string types = "")
    => $"#nullable disable\nusing System; using System.Collections.Generic; public enum Kind {{ None, Some = 5 }} public static class Snippet {{ {members} }} {types}";

  /// <summary>Holds the result of <c>F</c>, also where it traps, against the C# compiler's build, for the module and for the C# written of it.</summary>
  private static IrModule AgreesWithDotNet(string members, string types = "") {
    var source = Source(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Globals.Where(global => global.Type.IsArray), Is.Empty, "a table became state");
    var built = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.Compile(CSharpEmitter.Emit(module).Single(file => file.Path.EndsWith(".cs", System.StringComparison.Ordinal)).Content, false);
    foreach (var argument in new[] { -1, 0, 1, 2, 3 }) {
      var call = new PrototypeCall("F", [argument]);
      var expected = built.Outcome(call);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(expected), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(expected), $"{call} written back");
    }

    return module;
  }

  private static string[] Constants(IrModule module) => [.. module.Constants.Select(constant => $"{constant.Name}:{constant.Type}")];

  /// <summary>Test design 1 and 4: every read of a table, with an index before, in and behind it.</summary>
  [TestCase("return T[n].A * 1000 + T[n].Item2;", TestName = "an element")]
  [TestCase("var t = T[n]; t.A += 1; return t.A * 1000 + t.B;", TestName = "an entry")]
  [TestCase("return (T)[(n)].A + (T[n]).B + Snippet.T[n].A;", TestName = "in parentheses and with its class")]
  [TestCase("var i = (long)n; return T[i].A + T[(byte)n & 1].B;", TestName = "an index of another type")]
  [TestCase("var s = 0; for (var i = 0; i < T.Length; ++i) s = s * 3 + T[i].A; return s + n;", TestName = "the length")]
  [TestCase("var (a, b) = T[n]; return a * 1000 + b;", TestName = "a deconstruction")]
  [TestCase("(long a, _) = T[n]; int b; (_, b) = T[n]; return (int)a * 1000 + b;", TestName = "a deconstruction with discards and conversions")]
  [TestCase("(_, _) = T[n]; return 7;", TestName = "nothing but discards")]
  [TestCase("(n, _) = T[n]; return n;", TestName = "a target that is the index")]
  [TestCase("int b; (n, b) = T[n]; return n * 1000 + b;", TestName = "a target that is the index before another element")]
  [TestCase("var x = new int[3]; (x[1], x[n]) = T[1]; return x[0] * 100 + x[1] * 10 + x[2];", TestName = "elements as targets")]
  [TestCase("var s = 0; foreach (var (a, b) in T) { if (b == 2) continue; s = s * 7 + a + b * n; } return s;", TestName = "a loop with a deconstruction")]
  [TestCase("var s = 0; foreach (var (_, b) in T) s = s * 7 + b; foreach (var (_, _) in T) s += n; foreach ((long a, _) in T) s += (int)a; return s;", TestName = "loops with discards")]
  [TestCase("var s = 0; foreach (var t in T) { s = s * 7 + t.A + t.B; if (s > 100) break; } return s + n;", TestName = "a loop over the entries")]
  [TestCase("var s = 0L; foreach ((long, int) t in T) s = s * 7 + t.Item1 + t.Item2; return (int)s;", TestName = "a loop that converts the entries")]
  [TestCase("return T[n] == (10, 1) ? 1 : 0;", TestName = "a comparison")]
  [TestCase("return n > 5 ? nameof(T).Length : T[1].A;", TestName = "its name")]
  [TestCase("int G() => ++n; return T[G()].A * 1000 + n;", TestName = "an index that is a call")]
  [TestCase("var t = T[n++]; var (a, b) = T[n--]; return t.A * 1000 + a + b * 7 + n;", TestName = "an index with a step")]
  [TestCase("Func<int, int> f = i => T[i].A + T[i].B; return f(n);", TestName = "in a lambda")]
  [TestCase("try { return T[n].A; } catch (IndexOutOfRangeException) { return -7; }", TestName = "an index outside that is caught")]
  public void Read_IsThatOfTheEntry(string body) => AgreesWithDotNet($"{Table}public static int F(int n) {{ {body} }}");

  /// <summary>Test design 1: every form of the list.</summary>
  [TestCase("= [(1, 2), (3, 4)]")]
  [TestCase("= { (1, 2), (3, 4) }")]
  [TestCase("= new[] { (1, 2), ((3, 4)) }")]
  [TestCase("= new (int, int)[] { (1, 2), (3, 4) }")]
  [TestCase("= new (int, int)[2] { (1, 1 + 1), (C, -4) }")]
  public void List_IsTakenInEveryForm(string initializer)
    => AgreesWithDotNet($"private const int C = 3; private static readonly (int, int)[] T {initializer}; public static int F(int n) => T[n].Item1 * 10 + T[n].Item2;");

  /// <summary>Test design 2: the types of the elements at their ends.</summary>
  [TestCase("(sbyte A, ushort B)", "(-128, 65535)", "T[n].A + T[n].B")]
  [TestCase("(uint A, long B)", "(0xFFFFFFFF, long.MinValue)", "(int)(T[n].A >> 16) + (int)(T[n].B >> 60)")]
  [TestCase("(ulong A, float B)", "(ulong.MaxValue, 0.1f)", "(int)(T[n].A >> 60) + (int)(T[n].B * 100)")]
  [TestCase("(double A, char B)", "(1e300, '\\uffff')", "(T[n].A > 1e299 ? 1 : 0) + T[n].B")]
  [TestCase("(string A, int B)", "(\"ab\", 5)", "T[n].A.Length * 10 + T[n].B")]
  [TestCase("(Kind A, int B)", "(Kind.Some, 5)", "T[n].B")]
  public void Element_KeepsItsType(string type, string entry, string read)
    => AgreesWithDotNet($"private static readonly {type}[] T = [{entry}]; public static int F(int n) => {read};");

  /// <summary>Test design 2: a loop over texts, whose entries are no struct of the module.</summary>
  [Test]
  public void Texts_AreReadInALoop()
    => AgreesWithDotNet("private static readonly (string Name, int Id)[] T = [(\"a\", 1), (\"bcd\", 2)]; public static int F(int n) { var s = 0; foreach (var (name, id) in T) s = s * 10 + name.Length * id; return s + n; }");

  /// <summary>#4480: an entry with a text is the object that stands for the tuple.</summary>
  [TestCase("var t = T[n]; return t.Item1.Length * 10 + t.Item2;", TestName = "texts: an entry")]
  [TestCase("var (a, b) = T[n]; return a.Length * 10 + b;", TestName = "texts: a deconstruction")]
  [TestCase("return T[n].Item1.Length * 10 + T[n].Item2;", TestName = "texts: an element")]
  [TestCase("var s = 0; foreach (var t in T) s = s * 10 + t.Item1.Length + t.Item2; return s + n;", TestName = "texts: a loop over the entries")]
  [TestCase("static int G((string, int) t) => t.Item1.Length + t.Item2; return G(T[n]) * 10 + G(T[0]);", TestName = "texts: an argument")]
  [TestCase("var l = new List<(string, int)> { T[n], (\"xyz\", n) }; return l[0].Item1.Length * 100 + l[1].Item2;", TestName = "texts: in a list")]
  public void EntryWithAText_IsATuple(string body)
    => AgreesWithDotNet($"private static readonly (string, int)[] T = [(\"a\", 1), (\"bb\", 2), (\"\", -3)]; public static int F(int n) {{ {body} }}");

  /// <summary>#4480, test design 4: such a table that is written is refused as any other.</summary>
  [TestCase("T[0] = (\"c\", 3); return n;"), TestCase("var t = T; return t.Length;")]
  public void TableOfTexts_IsOnlyRead(string body)
    => CSharpSourceAgreement.RequireRefusal(Source($"private static readonly (string, int)[] T = [(\"a\", 1), (\"bb\", 2)]; public static int F(int n) {{ {body} }}"), "the table T of tuples, which is not only read by element");

  /// <summary>#4480, test design 4: an element that is written makes every tuple a value of its own, which one with a text is not.</summary>
  [Test]
  public void ElementOfATableOfTexts_IsNotWritten()
    => CSharpSourceAgreement.RequireRefusal(Source("private static readonly (string, int)[] T = [(\"a\", 1)]; public static int F(int n) { T[0].Item2 = 3; return n; }"), "beside a tuple an element of which is written");

  /// <summary>Test design 4: a table without an entry.</summary>
  [Test]
  public void EmptyTable_IsRead()
    => AgreesWithDotNet("private static readonly (int A, int B)[] T = []; public static int F(int n) { var s = T.Length; foreach (var (a, b) in T) s += a; return n > 0 ? T[0].B : s; }");

  /// <summary>Test design 5: a constant for each element that is read, no struct where only elements are.</summary>
  [TestCase("return T[n].B;", new[] { "T_B:u8[]" }, 0)]
  [TestCase("var (a, b) = T[n]; return a + b;", new[] { "T_A:i32[]", "T_B:u8[]" }, 0)]
  [TestCase("var s = 0; foreach (var (_, b) in T) s += b; return s;", new[] { "T_B:u8[]" }, 0)]
  [TestCase("var s = 0; foreach (var (a, b) in T) s += a + b; return s;", new[] { "T_A:i32[]", "T_B:u8[]" }, 0)]
  [TestCase("return T.Length;", new[] { "T_A:i32[]" }, 0)]
  [TestCase("var t = T[n]; return t.B;", new[] { "T_A:i32[]", "T_B:u8[]" }, 1)]
  [TestCase("return n;", new string[0], 0)]
  public void Module_HoldsWhatIsRead(string body, string[] constants, int structs) {
    var module = AgreesWithDotNet($"{Table}public static int F(int n) {{ {body} }}");
    Assert.That(Constants(module), Is.EqualTo(constants));
    Assert.That(module.Types.OfType<IrStructType>().Count(), Is.EqualTo(structs));
  }

  /// <summary>Test design 5: an element without a name, a name that is taken, and tables of several classes.</summary>
  [TestCase("private static readonly (int, int B)[] T = [(1, 2)]; public static int F(int n) => T[n].Item1 + T[n].Item2;", "", new[] { "T_Item1:i32[]", "T_B:i32[]" })]
  [TestCase("private static readonly (int A, int B)[] T = [(1, 2)]; private static int T_A(int n) => n; public static int F(int n) => T[n].A + T_A(n);", "", new[] { "T_A_2:i32[]" })]
  [TestCase("private static readonly (int A, int B)[] T = [(1, 2)], U = [(3, 4), (5, 6)]; public static int F(int n) => T[n].A + U[n].A;", "", new[] { "T_A:i32[]", "U_A:i32[]" })]
  [TestCase("public static int F(int n) => Tables.T[n].A;", "internal static class Tables { public static readonly (int A, int B)[] T = [(1, 2)]; }", new[] { "Tables_T_A:i32[]" })]
  [TestCase("public static int F(int n) => new Box().G(n);", "public sealed class Box { private static readonly (int A, int B)[] T = [(1, 2)]; public int G(int n) => T[n].A; }", new[] { "Box_T_A:i32[]" })]
  public void Constant_IsNamedAfterTableAndElement(string members, string types, string[] expected)
    => Assert.That(Constants(AgreesWithDotNet(members, types)), Is.EqualTo(expected));

  /// <summary>Test design 5: a table nothing reads is left out, whatever it lists.</summary>
  [TestCase("(int[] A, bool B)", "([1, 2], true), (new int[] { 3 }, false)")]
  [TestCase("(string A, (int, int) B)", "(null, (1, 2))")]
  public void UnreadTable_IsLeftOut(string type, string entries)
    => Assert.That(Constants(AgreesWithDotNet($"private static readonly {type}[] T = [{entries}]; public static int F(int n) => n;")), Is.Empty);

  /// <summary>Test design 6: what is refused, by name.</summary>
  [TestCase("T[0] = (1, 2); return n;", "the table T of tuples, which is not only read by element")]
  [TestCase("T[0].A = 1; return n;", "the table T of tuples, which is not only read by element")]
  [TestCase("++T[0].A; return n;", "the table T of tuples, which is not only read by element")]
  [TestCase("(T[0].A, _) = (1, 2); return n;", "the table T of tuples, which is not only read by element")]
  [TestCase("static void R(ref int x) => ++x; R(ref T[0].A); return n;", "a ref argument that names no variable, element or field")]
  [TestCase("static int G((int, byte)[] t) => t.Length; return G(T);", "the table T of tuples, which is not only read by element")]
  [TestCase("var t = T; return t.Length;", "the table T of tuples, which is not only read by element")]
  [TestCase("return T[^1].A;", "the table T of tuples, which is not only read by element")]
  [TestCase("return T[1..].Length;", "the table T of tuples, which is not only read by element")]
  [TestCase("var l = new List<(int, byte)>(T); return l.Count;", "the table T of tuples, which is not only read by element")]
  [TestCase("Array.Clear(T); return n;", "")]
  [TestCase("foreach (ref var t in T.AsSpan()) t.A = 1; return n;", "")]
  [TestCase("ref var t = ref T[0]; t.A = 1; return n;", "")]
  [TestCase("return System.Linq.Enumerable.Sum(T, t => t.A);", "")]
  [TestCase("foreach (var ((a, b), c) in N) n += a + b + c; return n;", "a nested deconstruction")]
  [TestCase("return N[n].Item2 + N[n].Item1.Item1;", "the table N of tuples with an element of the type (int, int)")]
  [TestCase("return B[n].A ? 1 : 0;", "the table B of tuples with an element of the type bool")]
  [TestCase("return S[n].A.Length;", "the table S of tuples with an element of the type string that is null")]
  [TestCase("return P[n].A;", "a static field of the type Tuple_i32_i32[]")]
  [TestCase("return M[n].A;", "a static field of the type Tuple_i32_i32[]")]
  [TestCase("return D[n].A;", "a static field of the type Tuple_i32_i32[]")]
  [TestCase("return C[n].A;", "a static field of the type Tuple_i32_i32[]")]
  [TestCase("return E;", "an initializer that reads the table T of tuples")]
  public void Refused_IsNamed(string body, string named) {
    var extra = body switch {
      _ when body.Contains("N", System.StringComparison.Ordinal) => "private static readonly ((int, int), int)[] N = [((1, 2), 3)]; ",
      _ when body.Contains("B[", System.StringComparison.Ordinal) => "private static readonly (bool A, int B)[] B = [(true, 1)]; ",
      _ when body.Contains("S[", System.StringComparison.Ordinal) => "private static readonly (string A, int B)[] S = [(null, 1)]; ",
      _ when body.Contains("P[", System.StringComparison.Ordinal) => "public static readonly (int A, int B)[] P = [(1, 1)]; ",
      _ when body.Contains("M[", System.StringComparison.Ordinal) => "private static (int A, int B)[] M = [(1, 1)]; ",
      _ when body.Contains("D[", System.StringComparison.Ordinal) => "private static readonly (int A, int B)[] D = [default, (1, 1)]; ",
      _ when body.Contains("C[", System.StringComparison.Ordinal) => "private static readonly (int A, int B)[] C = [(1, 1), (Math.Abs(2), 1)]; ",
      _ when body.Contains(" E;", System.StringComparison.Ordinal) => "private static int E = T.Length; ",
      _ => ""
    };
    var result = CSharpFrontend.Import("Snippet.cs", Source($"{extra}{Table}public static int F(int n) {{ {body} }}"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains(named).And.All.Contains("PLY1002"), string.Join("\n", result.Diagnostics));
  }

}
