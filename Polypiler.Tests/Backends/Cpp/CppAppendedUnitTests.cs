using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>One unit joined to a text that is given the result is appended as a character (#5016).</summary>
[TestFixture]
public sealed class CppAppendedUnitTests {

  private static string Emitted(string members)
    => string.Concat(CppEmitter.Emit(Legalize(ImportCSharp("public static class C { " + members + " }"), CppProfile.Cpp20), CppProfile.Cpp20).Select(file => file.Content));

  [TestCase("public static string F(string s, byte b) { s += (char)b; return s; }", "+= static_cast<char>(", TestName = "appended: a byte")]
  [TestCase("public static string F(string s, char c) { s += c; return s; }", "+= static_cast<char16_t>(c);", TestName = "appended: a wide unit")]
  [TestCase("private static string _s = \"\"; public static int F(byte b) { _s += (char)b; return _s.Length; }", "+= static_cast<char>(", TestName = "appended: to a global")]
  [TestCase("public sealed class T { private string _s = \"\"; public int Put(byte b) { this._s += (char)b; return this._s.Length; } }", "+= static_cast<char>(", TestName = "appended: to a field")]
  public void OneUnit_IsAppendedAsACharacter(string members, string expected) => Assert.That(Emitted(members), Does.Contain(expected).And.Not.Contain("string(1, "));

  [TestCase("public static string F(string s, byte a, byte b) { s = s + (char)a + (char)b; return s; }", TestName = "kept: two units")]
  [TestCase("public static string F(string s, byte b) { s = (char)b + s; return s; }", TestName = "kept: a unit in front")]
  [TestCase("public static string F(string s, byte b) { var t = s + (char)b; return t + s; }", TestName = "kept: another text")]
  public void AnyOtherJoin_KeepsTheTextOfAUnit(string members) => Assert.That(Emitted(members), Does.Contain("string(1, "));

  private const string Program = """
    using System;
    public static class Units {
      private sealed class Log { public string Text = "-"; public void Put(int n) { this.Text += (char)n; } }
      private static string _all = "";
      private static int Hash(string s) { var h = 17; foreach (var c in s) h = unchecked(h * 31 + c); return h; }
      public static int Variable(int n) { var s = ""; for (var i = 0; i < 4; ++i) s += (char)(n + i); return Hash(s); }
      public static int Field(int n) { var log = new Log(); log.Put(n); log.Put(n >> 1); return Hash(log.Text); }
      public static int Element(int n) { var a = new[] { "a", "b" }; a[n & 1] += (char)n; return Hash(a[0]) ^ Hash(a[1]); }
      public static int Global(int n) { _all = "g"; _all += (char)n; return Hash(_all); }
      public static int Own(int n) { var s = "ab" + n; for (var i = 0; i < 5; ++i) s += s[i]; return Hash(s); }
      public static int Outside(int n) { var s = "abc"; try { s += s[n]; } catch (IndexOutOfRangeException) { s += '!'; } return Hash(s); }
    }
    """;

  private const string DotNet = """
    Variable: 15700883 15762451 19610451 19641235 23550803 23581587 2033037971
    Field: 549692 549755 553692 553724 557724 557756 2613950
    Element: 18913 18915 20062 20065 20190 20193 84477
    Global: 19530 19532 19657 19658 19785 19786 85062
    Own: -865279790 -808019566 -811196431 -782567279 -758099599 -729470447 1619724786
    Outside: 18686928 18686930 18686864 18686864 18686864 18686864 18686864
    """;

  [Test, Category("Slow")]
  public void AppendedUnits_GiveTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "units", DotNet, [0, 2, 127, 128, 255, 256, 65532], standard);

}
