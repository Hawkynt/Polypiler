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
/// Bytes written as text, <c>Convert.FromHexString</c> and <c>Convert.FromBase64String</c> (#3134). Held against
/// the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpTextDecoderTests {

  private static readonly string[] _decoders = ["FromHexString", "FromBase64String"];

  private static string Source(string members) => $"#nullable disable\nusing System; public static class Snippet {{ {members} }}";

  private static IrModule AgreesWithDotNet(string members, params object[] arguments) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(members));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(Source(members), false);
    foreach (var argument in arguments.Length > 0 ? arguments : [-1, 0, 1, 2]) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static IEnumerable<string> Decoders(IrModule module) => module.Functions.Select(function => function.Name).Where(name => _decoders.Any(name.StartsWith));

  /// <summary>Test design 1: a field decoded from a constant is a constant table, and nothing is decoded at run time.</summary>
  [TestCase("private static readonly byte[] T = Convert.FromHexString(\"0A1bfF\");", new long[] { 10, 27, 255 })]
  [TestCase("private static readonly byte[] T = (Convert.FromHexString(\"0A\" + \"1b\" + \"fF\"));", new long[] { 10, 27, 255 })]
  [TestCase("private const string D = \"0A1bfF\"; public static readonly byte[] T = Convert.FromHexString(D);", new long[] { 10, 27, 255 })]
  [TestCase("private static readonly byte[] T = Convert.FromBase64String(\"Chv/\");", new long[] { 10, 27, 255 })]
  [TestCase("private static readonly byte[] T = Hex(\"0A1bfF\"); private static byte[] Hex(string s) => Convert.FromHexString(s);", new long[] { 10, 27, 255 })]
  [TestCase("private static readonly byte[] T = Hex(\"Chv/\"); private static byte[] Hex(string s) { return Convert.FromBase64String(s); }", new long[] { 10, 27, 255 })]
  public void FieldOfAConstantText_IsATable(string field, long[] bytes) {
    var module = AgreesWithDotNet($"{field} public static int F(int n) => T[n] + T.Length;");
    Assert.That(module.Constants.Single(constant => constant.Name == "T").Values, Is.EqualTo(bytes));
    Assert.That(module.Globals, Is.Empty);
  }

  /// <summary>Test design 1: written, it is an array of the module; rows and locals are arrays of the bytes, new each time.</summary>
  [TestCase("private static readonly byte[] T = Convert.FromHexString(\"0A1BFF\"); public static int F(int n) => ++T[n];")]
  [TestCase("private static readonly byte[][] T = [Convert.FromHexString(\"0A1B\"), Convert.FromBase64String(\"QUI=\")]; public static int F(int n) => T[n][1];")]
  [TestCase("public static int F(int n) { var a = Convert.FromHexString(\"0A1BFF\"); a[0] += 2; var b = Convert.FromHexString(\"0A1BFF\"); return a[n] * 256 + b[n]; }")]
  [TestCase("public static int F(int n) => Convert.FromHexString(\"\").Length + Convert.FromBase64String(\" \").Length + n;")]
  public void ConstantText_IsDecodedByTheImport(string members) => Assert.That(Decoders(AgreesWithDotNet(members)), Is.Empty);

  /// <summary>Test design 1: a method that does more than hand its parameter on, or is given no constant, is called.</summary>
  [TestCase("private static byte[] H(string s) => Convert.FromHexString(s + \"00\"); public static int F(int n) => H(\"0A1B\")[n];")]
  [TestCase("private static byte[] H(string s) => Convert.FromHexString(D); private const string D = \"0A1BFF\"; public static int F(int n) => H(\"FF\")[n];")]
  [TestCase("private static byte[] H(string s) { ++_n; return Convert.FromHexString(s); } private static int _n; public static int F(int n) { _n = n; return H(\"0A1B\")[0] + _n; }")]
  [TestCase("private static byte[] H(string s) => K(s); private static byte[] K(string s) => [(byte)s.Length]; public static int F(int n) => H(\"0A1B\")[n];")]
  [TestCase("private static byte[] H(string s) => Convert.FromHexString(s); public static int F(int n) => H(n > 0 ? \"0A1B\" : \"0C\")[0];")]
  public void OtherMethod_IsCalled(string members) {
    var module = AgreesWithDotNet(members);
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "F").Body).OfType<IrCall>().Single().Function, Is.EqualTo("H"));
  }

  /// <summary>Test design 1: what takes a constant text and is no static method of one parameter is what the source says.</summary>
  [TestCase("public static int F(int n) { byte[] H(string s) => Convert.FromHexString(s); return H(\"0A1BFF\")[n]; }")]
  [TestCase("private static byte[] H(string s, int skip = 1) => Convert.FromHexString(s)[skip..]; public static int F(int n) => H(\"0A1BFF\")[n];")]
  [TestCase("private sealed class Box { public byte[] H(string s) => Convert.FromHexString(s); } public static int F(int n) => new Box().H(\"0A1BFF\")[n];")]
  [TestCase("private static byte[] H(string s) { if (_n > 5) return []; return Convert.FromHexString(s); } private static int _n; public static int F(int n) { _n = n * 5; return H(\"0A1B\")[1]; }")]
  [TestCase("public static int F(int n) => int.Parse(\"12\") + n;")]
  public void OtherCallee_IsWhatTheSourceSays(string members) => AgreesWithDotNet(members);

  private static string Shown(string method)
    => $"public static string F(string s) {{ try {{ var t = \"\"; foreach (var b in Convert.{method}(s)) t += b + \",\"; return t; }} catch (FormatException e) {{ return e.Message; }} }}";

  /// <summary>Test design 2 and 3: hexadecimal digits known at run time, the characters beside them, and an odd length.</summary>
  [Test]
  public void HexadecimalDigits_AreDecodedAsInDotNet() {
    string[] texts = ["", "0", "00", "09afAF", "FFfe", "0g", "gg0", "0/", "0:", "0@", "0G", "0`", " 00 ", "0x", "0\u0130", "\uff11\uff11", "-1", "0\0", "0\u0010"];
    Assert.That(Decoders(AgreesWithDotNet(Shown("FromHexString"), texts)), Is.EqualTo(new[] { "FromHexString" }));
  }

  /// <summary>Test design 2, 3 and 4: Base64 known at run time, its padding, its white space, and what is none of it.</summary>
  [Test]
  public void Base64_IsDecodedAsInDotNet() {
    string[] texts = [
      "", "  ", "QQ==", "QR==", "QUI=", "QUJD", "QUJDRA==", "AZaz", "09+/", "////", "Q U\nJ\tD\r", "QQ= =", " Q Q==\n",
      "QQ", "QQ=", "Q===", "====", "=", "=QQ=", "QQ==QQ==", "QUJD====", "QUI=QUJD", "AB=C", "QUJDQ", "QUJD=",
      "QQ-_", "QQ@A", "QQ[A", "QQ`A", "QQ{A", "QQ.A", "QQ:A", "QQ*A", "QQ,A", "\vQQ==", "\fQQ==", "\u00a0QQ==", "QQ==\0", "Q\u0141=="
    ];
    Assert.That(Decoders(AgreesWithDotNet(Shown("FromBase64String"), texts)), Is.EqualTo(new[] { "FromBase64String" }));
  }

  /// <summary>Test design 5: one function for all calls, under a name the source leaves free; an initializer may call it.</summary>
  [TestCase("public static int F(string s) => Convert.FromHexString(s).Length + Convert.FromHexString(s + s).Length;", "FromHexString")]
  [TestCase("private static byte[] FromHexString(string s) => Convert.FromHexString(s); public static int F(string s) => FromHexString(s).Length;", "FromHexString,FromHexString_2")]
  [TestCase("private const string D = \"0A\"; private static string Twice(string s) => s + s; private static readonly byte[] T = Convert.FromHexString(Twice(D)); public static int F(string s) => T.Length + s.Length;", "FromHexString")]
  public void Function_IsAddedOnce(string members, string names) {
    var module = AgreesWithDotNet(members, "", "0A", "0A0B");
    Assert.That(string.Join(',', Decoders(module)), Is.EqualTo(names));
    Assert.That(module.Functions.Single(function => function.Name == names.Split(',')[^1]).IsPublic, Is.False);
  }

  /// <summary>Test design 6: a constant .NET refuses throws when the call is run, not when it is imported.</summary>
  [TestCase("Convert.FromHexString(\"0A1\")")]
  [TestCase("Convert.FromBase64String(\"QQ\")")]
  public void ConstantThatIsNoText_ThrowsWhereItIsRun(string call) => AgreesWithDotNet($"public static string F(int n) {{ try {{ return n > 0 ? \"\" + {call}.Length : \"none\"; }} catch (FormatException e) {{ return e.Message; }} }}");

  /// <summary>The C# written for the newest and the oldest profile compiles, with a table and both functions.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void GeneratedCSharp_Compiles(string profile) {
    var target = CSharpProfile.Parse(profile);
    var module = PrototypeFixture.Import("Snippet.cs", Source("private static readonly byte[] T = Convert.FromHexString(\"0A\"); public static int F(string s) => Convert.FromHexString(s).Length + Convert.FromBase64String(s)[0] + T[0];"));
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>Test design 7: the overloads that take a span stay refused, by name.</summary>
  [TestCase("Convert.FromHexString(\"0A\"u8).Length", "Convert.FromHexString")]
  [TestCase("Convert.FromHexString(\"0A\".AsSpan()).Length", "Convert.FromHexString")]
  [TestCase("Convert.FromBase64CharArray(new char[4], 0, 4).Length", "Convert.FromBase64CharArray")]
  public void OtherOverload_IsRefusedByName(string value, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source($"public static int F(int n) => {value};"));
    Assert.That(result.Module, Is.Null);
    Assert.That((result.Diagnostics[0].Code, result.Diagnostics[0].Message), Is.EqualTo(("PLY1002", $"'{named}' is not supported yet")));
  }

}
