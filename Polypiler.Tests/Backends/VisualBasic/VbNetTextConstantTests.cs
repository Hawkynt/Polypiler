using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Texts with characters beyond printable ASCII as constants of Visual Basic .NET (#3631): their form, and that
/// the compiled text is the one of the IR.
/// </summary>
[TestFixture]
internal sealed class VbNetTextConstantTests {

  private const string Import = "Option Compare Binary\nImports Microsoft.VisualBasic\n";

  private static string Emitted(IrModule module, VisualBasicProfile? profile = null) {
    profile ??= VisualBasicProfile.VbNetLatest;
    return VisualBasicEmitter.Emit(VisualBasicEmitter.Legalize(module, () => throw new InvalidOperationException("no library is needed"), profile, FloatMode.Accurate), profile)[0].Content;
  }

  private static IrModule Returning(string text) => new("M", [new IrFunction("F", true, IrType.String, [], [], new IrBlock([new IrReturn(new IrStrConst(text))]))]);

  /// <summary>Test design 1 to 3: the form of a text and the text it is.</summary>
  [TestCase("", "\"\"")]
  [TestCase(" ~", "\" ~\"")]
  [TestCase("say \"x\"", "\"say \"\"x\"\"\"")]
  [TestCase("a\nb", "\"a\" & vbLf & \"b\"")]
  [TestCase("\r\n", "vbCrLf")]
  [TestCase("\n\r", "vbLf & vbCr")]
  [TestCase("\r\r\n", "vbCr & vbCrLf")]
  [TestCase("a\r", "\"a\" & vbCr")]
  [TestCase("\t", "vbTab")]
  [TestCase("\0", "CStr(ChrW(0))")]
  [TestCase("\b", "CStr(ChrW(8))")]
  [TestCase("\v", "CStr(ChrW(11))")]
  [TestCase("\u001F", "CStr(ChrW(31))")]
  [TestCase("\u007F", "CStr(ChrW(127))")]
  [TestCase("\u0080", "CStr(ChrW(128))")]
  [TestCase("\u201C", "CStr(ChrW(8220))")]
  [TestCase("\uFFFF", "CStr(ChrW(65535))")]
  [TestCase("\uD83D\uDD10", "ChrW(55357) & ChrW(56592)")]
  [TestCase("caf\u00E9!", "\"caf\" & ChrW(233) & \"!\"")]
  public void AText_IsAConstant(string text, string expected) => Gives(text, expected);

  /// <summary>Test design 2: lone surrogates, which a test case's name cannot hold.</summary>
  [TestCase(0xD800)]
  [TestCase(0xDFFF)]
  public void ALoneSurrogate_IsItsCode(int code) => Gives(((char)code).ToString(), $"CStr(ChrW({code}))");

  private static void Gives(string text, string expected) {
    foreach (var profile in new[] { VisualBasicProfile.VbNetLatest, VisualBasicProfile.Parse("vbnet/vb9"), VisualBasicProfile.Parse("vbnet/vb9/netstandard2.0") }) {
      var source = Emitted(Returning(text), profile);
      Assert.That(source, Does.Contain($"Return {expected}\n"));
      Assert.That(source.Contains(Import, StringComparison.Ordinal), Is.EqualTo(expected.Contains("ChrW", StringComparison.Ordinal) || expected.Contains("vb", StringComparison.Ordinal)));
      Assert.That(VbNetFixtures.Complaints(source, profile), Is.Empty, source);
      Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(source, profile), "F").Invoke(null, []), Is.EqualTo(text), source);
    }
  }

  /// <summary>Test design 3: a table and a constant of the module; the constant is one of the compiled assembly, too.</summary>
  [Test]
  public void ConstantsAndTables_HoldTheTexts() {
    var one = new IrModuleConst("One", IrType.String, []) { Strings = ["\u00E9"] };
    var many = new IrModuleConst("Many", IrType.Array(IrType.String), []) { Strings = ["\u10A9", "b", "\u10AA\u10AB", "\n", ""] };
    var n = new IrLocal("n", IrType.I32);
    var read = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrConstRef(one), new IrArrayLoad(new IrConstRef(many), new IrLocalRef(n))]);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.String, [n], [], new IrBlock([new IrReturn(read)]))]) { Constants = [one, many] };
    var source = Emitted(module);
    Assert.That(source, Does.Contain("Private Const One As String = CStr(ChrW(233))\n").And.Contain("{ChrW(4265), \"b\", ChrW(4266) & ChrW(4267), vbLf, \"\"}"));
    var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(source), "F");
    Assert.That(many.Strings.Select((_, index) => procedure.Invoke(null, [index])), Is.EqualTo(many.Strings.Select(text => "\u00E9" + text)));
    Assert.That(procedure.DeclaringType!.GetField("One", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue(), Is.EqualTo("\u00E9"));
  }

  private static string Agrees(string methods, IEnumerable<object> arguments) {
    var module = PrototypeFixture.Import("Texts.cs", "using System; public static class Texts { " + methods + " }");
    var written = "";
    foreach (var profile in new[] { VisualBasicProfile.Parse("vbnet/vb9"), VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = false }, VisualBasicProfile.VbNetLatest }) {
      var translation = VbNetFixtures.Translate(module, profile);
      Assert.That(translation.Problems, Is.Empty);
      written = translation.Source!;
      var procedure = VbNetFixtures.Procedure(VbNetFixtures.Load(written, profile, profile.RemoveIntegerChecks), "F");
      foreach (var argument in arguments) {
        var call = new PrototypeCall("F", [argument]);
        Assert.That(PrototypeFixture.InvokedOutcome(procedure, call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), written);
      }
    }

    return written;
  }

  /// <summary>Test design 1, 3 and 4: one character alone where a text is concatenated, compared, searched for and chosen by.</summary>
  [TestCase("public static string F(string s) { return s + \"\\u00E9\" + s.Length; }")]
  [TestCase("public static string F(string s) { return \"\\u00E9\" + s.Replace(\"\\u00E9\", \"\\n\"); }")]
  [TestCase("public static string F(string s) { return s == \"\\u00E9\" ? \"\\u20AC\" : \"\\r\\n\"; }")]
  [TestCase("public static int F(string s) { return s.IndexOf(\"\\u00E9\", StringComparison.Ordinal) * 100 + \"\\u20AC\".Length; }")]
  [TestCase("public static int F(string s) { switch (s) { case \"\\u00E9\": return 1; case \"a\\u00E9\": return 2; default: return 3; } }")]
  public void OneCharacterAlone_IsAString(string methods) => Assert.That(Agrees(methods, ["\u00E9", "a\u00E9", "", "x"]), Does.Contain("ChrW(233)").And.Not.Contain("PlyChr"));

  /// <summary>Test design 5: names of the source that would hide what a text is written with.</summary>
  [Test]
  public void NamesLikeTheConstants_AreRenamed()
    => Assert.That(Agrees("static string chrw(int vbLf) { return vbLf + \"\\u00E9\\n\"; } public static string F(int n) { var VBTAB = n * 2; var vbCr = VBTAB + 1; return chrw(VBTAB) + \"\\t\\r\" + vbCr + \"\\r\\n\"; }", [4, 7]), Does.Contain("ChrW(233) & vbLf"));

  /// <summary>Test design 6: a file of printable ASCII imports nothing.</summary>
  [Test]
  public void PrintableText_NeedsNoImport() => Assert.That(Agrees("public static string F(int n) { return \"n = \" + n; }", [4]), Does.Not.Contain("Imports").And.Not.Contain("ChrW"));

}
