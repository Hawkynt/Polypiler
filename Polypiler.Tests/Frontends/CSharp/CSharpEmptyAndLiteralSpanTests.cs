using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Spans that name no array: the empty ones of <c>default</c>, <c>null</c>, <c>new()</c> and <c>Empty</c>, and the
/// bytes of UTF-8 literals (#3128). Held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpEmptyAndLiteralSpanTests {

  private const string Sum = "private static int Sum(ReadOnlySpan<byte> v) { var s = v.IsEmpty ? -7 : v.Length; foreach (var b in v) s = s * 31 + b; return s; } private static int Long(Span<ulong> v) => v.Length; ";

  private static string Source(string members) => $"#nullable disable\nusing System; public static class Snippet {{ {Sum}{members} }}";

  private static IrModule AgreesWithDotNet(string members) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(members));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(Source(members), false);
    foreach (var argument in new[] { -1, 0, 1, 3 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Body(string body) => $"public static int F(int n) {{ {body} }}";

  private static IEnumerable<string> Tables(IrModule module) => module.Constants.Select(constant => constant.Name);

  /// <summary>Test design 1 and 2: every way to write an empty view, at every place a value stands.</summary>
  [TestCase("return Sum(default) + n;")]
  [TestCase("return Sum((default)) + n;")]
  [TestCase("return Sum(default(ReadOnlySpan<byte>)) + n;")]
  [TestCase("return Sum(default(Span<byte>)) + n;")]
  [TestCase("return Sum(null) + n;")]
  [TestCase("return Sum(new()) + n;")]
  [TestCase("return Sum(new ReadOnlySpan<byte>()) + n;")]
  [TestCase("return Sum(new Span<byte> { }) + n;")]
  [TestCase("return Sum(ReadOnlySpan<byte>.Empty) + n;")]
  [TestCase("return Sum(Span<byte>.Empty) + Span<int>.Empty.Length + n;")]
  [TestCase("return Long(default) + Long(null) + n;")]
  [TestCase("ReadOnlySpan<byte> s = default; if (n > 0) s = new byte[] { 1, 2 }; return Sum(s);")]
  [TestCase("ReadOnlySpan<byte> s = new byte[3]; if (n > 0) s = default; return Sum(s);")]
  [TestCase("var a = new byte[] { 4, 5 }; return Sum(n > 0 ? a.AsSpan() : default);")]
  [TestCase("Span<byte> s = default; return s[n];")]
  [TestCase("ReadOnlyMemory<byte> m = default; return m.Length + n;")]
  [TestCase("var m = Memory<byte>.Empty; return m.Length + Sum(m.Span) + n;")]
  [TestCase("ReadOnlySpan<byte> P() => default; return Sum(P()) + n;")]
  public void EmptyView_HasNoElements(string body) => Assert.That(Tables(AgreesWithDotNet(Body(body))), Is.Empty);

  /// <summary>Test design 2: a member of the source named <c>Empty</c> is what the source says.</summary>
  [Test]
  public void OwnMemberNamedEmpty_KeepsItsElements()
    => AgreesWithDotNet("private static ReadOnlySpan<byte> Empty => [1, 2]; public static int F(int n) => Snippet.Empty.Length * 10 + Sum(Snippet.Empty) + n;");

  /// <summary>Test design 3: a literal as a view, at every place a value stands: one table of the module, read and never copied.</summary>
  [TestCase("return Sum(\"abc\"u8) + n;")]
  [TestCase("return Sum((\"abc\"u8)) + Sum(\"abc\"u8) * n;")]
  [TestCase("return \"abc\"u8[n];")]
  [TestCase("return \"abc\"u8.Length + n;")]
  [TestCase("var s = \"abc\"u8; return s[^1] + s[n];")]
  [TestCase("return Sum(\"abc\"u8[1..]) + Sum(\"abc\"u8.Slice(n & 1)) + \"abc\"u8[..^1].Length;")]
  [TestCase("var s = n; foreach (var b in \"abc\"u8) s = s * 31 + b; return s;")]
  [TestCase("var a = new byte[5]; \"abc\"u8.CopyTo(a.AsSpan(n & 1)); return Sum(a);")]
  [TestCase("ReadOnlySpan<byte> s = new byte[] { 97, 98, (byte)(98 + n), 0 }.AsSpan(0, 3); return s.SequenceEqual(\"abc\"u8) ? 1 : 0;")]
  [TestCase("return Sum(n > 0 ? \"abc\"u8 : default);")]
  [TestCase("return Sum(\"a\"u8 + \"bc\"u8) + n;")]
  [TestCase("return Sum(\"\"\"abc\"\"\"u8) + n;")]
  public void Literal_IsOneTableOfTheModule(string body) {
    var module = AgreesWithDotNet(Body(body));
    Assert.That(Tables(module), Is.EqualTo(new[] { "Utf8_abc" }));
    Assert.That(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>().Any(node => node.Op is IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewToArray && node.Arguments.Count == 3), Is.False);
  }

  /// <summary>Test design 4: characters of one to four bytes, escapes, long texts and none; names that differ in case alone, and one the source has.</summary>
  [TestCase("return Sum(\"\"u8) + n;", new string[0])]
  [TestCase("return Sum(\"\\0\"u8) + n;", new[] { "Utf8_1" })]
  [TestCase("return Sum(\"RIFF\"u8) * n + Sum(\"\\u00e9\\u20ac\\U0001F600\"u8) - Sum(\"a b\"u8);", new[] { "Utf8_RIFF", "Utf8_2", "Utf8_3" })]
  [TestCase("return Sum(\"abcdefghijklmnop\"u8) * n + Sum(\"abcdefghijklmnopq\"u8);", new[] { "Utf8_abcdefghijklmnop", "Utf8_2" })]
  [TestCase("return Sum(\"ab\"u8) * n + Sum(\"AB\"u8) + Sum(\"aB\"u8);", new[] { "Utf8_ab", "Utf8_2", "Utf8_3" })]
  [TestCase("return Sum(\"x\"u8) * n + Utf8_x; } private static int Utf8_x => 5; private static void G() {", new[] { "Utf8_x", "Utf8_x_2" })]
  public void Literal_IsNamedAfterItsText(string body, string[] names) => Assert.That(Tables(AgreesWithDotNet(Body(body))), Is.EqualTo(names));

  /// <summary>Test design 5: the copy of a literal is a new array each time.</summary>
  [TestCase("var a = \"abc\"u8.ToArray(); a[0] += 2; var b = \"abc\"u8.ToArray(); return a[n] * 256 + b[n];")]
  [TestCase("var r = new[] { \"abc\"u8.ToArray(), (\"d\"u8 + \"ef\"u8).ToArray() }; return r[1][n] - r[0][n];")]
  public void CopyOfALiteral_IsANewArray(string body) => Assert.That(Tables(AgreesWithDotNet(Body(body))), Is.Empty);

  /// <summary>Test design 6: a field that is the copy of a literal is a table as a list of constants is, also a public one.</summary>
  [TestCase("private static readonly byte[] M = \"MZ\\x90\"u8.ToArray(); public static int F(int n) => M[n] + M.Length;")]
  [TestCase("public static readonly byte[] M = (\"MZ\"u8 + \"PE\"u8).ToArray(); public static int F(int n) => Sum(M) + M[n];")]
  [TestCase("private static ReadOnlySpan<byte> M => \"MZ\"u8 + \"PE\"u8; public static int F(int n) => M.Length + M[n];")]
  public void FieldOfALiteral_IsATable(string members) {
    var module = AgreesWithDotNet(members);
    Assert.That((Tables(module).Single(), module.Globals.Count), Is.EqualTo(("M", 0)));
  }

  /// <summary>Test design 6: written or handed on, it is an array of the module, and an initializer may read a literal.</summary>
  [TestCase("private static readonly byte[] M = \"MZPE\"u8.ToArray(); public static int F(int n) => ++M[n];")]
  [TestCase("private static readonly byte[] M = \"MZPE\"u8.ToArray(); private static byte[] G() => M; public static int F(int n) => G()[n];")]
  [TestCase("private static readonly int M = Sum(\"MZ\"u8); public static int F(int n) => M + n;")]
  [TestCase("private static readonly int M = Sum(default); public static int F(int n) => M + n;")]
  [TestCase("private static readonly byte[] M = [.. \"MZ\"u8, 0, 1]; public static int F(int n) => M[n];")]
  public void FieldThatIsNoTable_IsAGlobal(string members) => Assert.That(AgreesWithDotNet(members).Globals.Single().Name, Is.EqualTo("M"));

  /// <summary>The C# written for the newest and the oldest profile compiles, with the table and an empty view.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void GeneratedCSharp_Compiles(string profile) {
    var target = CSharpProfile.Parse(profile);
    var module = PrototypeFixture.Import("Snippet.cs", Source(Body("return Sum(default) + Sum(\"abc\"u8) + \"abc\"u8.ToArray()[n];")));
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    Assert.That(text, Does.Contain("Utf8_abc"));
  }

  /// <summary>Test design 7: what stays refused, by name.</summary>
  [TestCase("ReadOnlySpan<byte> s = new byte[n]; return s == default ? 1 : 0;", "a comparison of two spans")]
  [TestCase("ReadOnlySpan<byte> s = new byte[n]; return s != \"abc\"u8 ? 1 : 0;", "a comparison of two spans")]
  [TestCase("ReadOnlySpan<char> s = default; return s.Length;", "System.ReadOnlySpan<char>")]
  [TestCase("var Utf8_abc = n; return Sum(\"abc\"u8) + Utf8_abc;", "a variable with the name of the field 'Utf8_abc' it is used next to")]
  [TestCase("var x = 1; var s = new Span<int>(ref x); return s.Length;", "new span<i32> of a reference")]
  public void OtherForm_IsRefusedByName(string body, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(Body(body)));
    Assert.That(result.Module, Is.Null);
    Assert.That((result.Diagnostics[0].Code, result.Diagnostics[0].Message), Is.EqualTo(("PLY1002", $"'{named}' is not supported yet")));
  }

}
