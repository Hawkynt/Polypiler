using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Operations on enums in Go (#3728, #3735).</summary>
[TestFixture]
public sealed class EnumTests {

  private const string Types = """
    using System;
    public enum Color : byte { Red, Green = 5, Blue }
    public enum Dense { Zero, One, Two }
    public enum Around : short { Before = -1, At, Behind }
    public enum Twice { A = 1, B = 1, C = 4 }
    public enum Nothing { }
    [Flags] public enum Mode : byte { None, Read = 1, Write = 2, Both = 3 }
    [Flags] public enum Top : sbyte { Low = 1, Sign = -128 }
    """;

  private static string Emitted(string member) => GoIr.Emit(PrototypeFixture.Import("S.cs", $"{Types}\npublic static class T {{ private static Mode Next(int v) => (Mode)v; {member} }}"));

  [TestCase("public static string F(Color c) => c.ToString();", "return plyTextOfColor(c)")]
  [TestCase("public static string F(Color c) => c.ToString();", "\tcase 5:\n\t\treturn \"Green\"\n")]
  [TestCase("public static string F(Color c) => c.ToString();", "return strconv.FormatUint(uint64(v), 10)")]
  [TestCase("public static string F(Around a) => a.ToString();", "return strconv.FormatInt(int64(v), 10)")]
  [TestCase("public static string F() => Color.Green.ToString();", "return \"Green\"")]
  [TestCase("public static string F() => ((Color)9).ToString();", "return \"9\"")]
  [TestCase("public static string F(Mode m) => m.ToString();", "\tif rest&3 == 3 {\n\t\trest &^= 3\n\t\ttext = \", Both\" + text\n\t}\n\tif rest&2 != 0 {")]
  [TestCase("public static string F(Top t) => t.ToString();", "if rest&-128 != 0 {")]
  public void TheText_IsASwitchOverTheMembers(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  [TestCase("public static bool F(Dense d) => Enum.IsDefined(d);", "return v >= 0 && v <= 2")]
  [TestCase("public static bool F(Around a) => Enum.IsDefined(a);", "return v >= -1 && v <= 1")]
  [TestCase("public static bool F(Mode m) => Enum.IsDefined(m);", "return v <= 3")]
  [TestCase("public static bool F(Color c) => Enum.IsDefined(c);", "case 0, 5, 6:")]
  [TestCase("public static bool F(Twice t) => Enum.IsDefined(t);", "case 1, 4:")]
  [TestCase("public static bool F(Nothing n) => Enum.IsDefined(n);", "func plyIsNothing(v int32) bool {\n\treturn false\n}")]
  public void AMember_IsFoundByItsValue(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  [TestCase("public static bool F(Mode m) => m.HasFlag(Mode.Write);", "return m&2 != 0")]
  [TestCase("public static bool F(Mode m) => m.HasFlag(Mode.Both);", "return m&3 == 3")]
  [TestCase("public static bool F(Mode m, Mode f) => m.HasFlag(f);", "return m&f == f")]
  [TestCase("public static bool F(Mode m) => m.HasFlag(Next(1));", ":= next(1)")]
  public void AFlag_IsATestOfItsBits(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  /// <summary>The value is computed in front of a flag that is.</summary>
  [Test]
  public void AComputedFlag_IsComputedBehindTheValue() {
    var text = Emitted("public static bool F() => Next(1).HasFlag(Next(2));");
    Assert.That(text.IndexOf(":= next(1)", System.StringComparison.Ordinal), Is.Positive.And.LessThan(text.IndexOf(":= next(2)", System.StringComparison.Ordinal)));
  }

  [TestCase("public static string[] F() => Enum.GetNames(typeof(Color));", "return []string{\"Red\", \"Green\", \"Blue\"}")]
  [TestCase("public static Around[] F() => Enum.GetValues<Around>();", "return []int16{0, 1, -1}")]
  [TestCase("public static string[] F() => Enum.GetNames(typeof(Nothing));", "return []string{}")]
  public void TheMembers_AreANewSlice(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  /// <summary>One function serves every use of an enum.</summary>
  [Test]
  public void TwoUses_ShareOneFunction() {
    var text = Emitted("public static string F(Color a, Color b) => a.ToString() + b; public static bool G(Color a, Color b) => Enum.IsDefined(a) && Enum.IsDefined(b);");
    Assert.That((text.Split("func plyTextOfColor(").Length, text.Split("func plyIsColor(").Length), Is.EqualTo((2, 2)));
  }

  [TestCase("public static Color F(string s) => (Color)Enum.Parse(typeof(Color), s);", "return plyParseColor(s)")]
  [TestCase("public static Color F(string s) => (Color)Enum.Parse(typeof(Color), s);", "\tif plyDigits(s) != \"\" {\n\t\treturn uint8(plyParseUint(s, 8))\n\t}")]
  [TestCase("public static Color F(string s) => (Color)Enum.Parse(typeof(Color), s);", "\t\tswitch strings.TrimSpace(name) {\n\t\tcase \"Red\":\n\t\tcase \"Green\":\n\t\t\tv |= 5\n")]
  [TestCase("public static Color F(string s) => (Color)Enum.Parse(typeof(Color), s, true);", "return plyParseColorFold(s)")]
  [TestCase("public static Color F(string s) => (Color)Enum.Parse(typeof(Color), s, true);", "switch strings.Map(plyUpperRune, strings.TrimSpace(name)) {\n\t\tcase \"RED\":")]
  [TestCase("public static Color F(string s, bool fold) => Enum.Parse<Color>(s, fold);", "return plyParseColorCase(s, fold)")]
  [TestCase("public static Color F(string s, bool fold) => Enum.Parse<Color>(s, fold);", "\tif fold {\n\t\treturn plyParseColorFold(s)\n\t}\n\treturn plyParseColor(s)\n")]
  [TestCase("public static Twice F(string s) => Enum.Parse<Twice>(s);", "case \"A\", \"B\":\n\t\t\tv |= 1\n")]
  [TestCase("public static Top F(string s) => Enum.Parse<Top>(s);", "v |= -128")]
  [TestCase("public static Nothing F(string s) => Enum.Parse<Nothing>(s);", "\t\treturn int32(plyParseInt(s, 32))\n\t}\n\tpanic(\"unknown name\")\n}")]
  [TestCase("private enum Int { One = 1 } public static int F(string s) => (int)Enum.Parse<Int>(s);", "func plyParseInt2(s string) int32 {")]
  [TestCase("private enum Mixed { a = 1, A = 2, \u017F = 4 } public static int F(string s) => (int)Enum.Parse<Mixed>(s, true);", "case \"A\":\n\t\t\tv |= 1\n\t\tcase \"\u017F\":")]
  public void AText_IsReadByASwitchOverTheNames(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  /// <summary>A clause for the class of an unknown name asks for its text.</summary>
  [Test]
  public void AClause_AsksForAnUnknownName()
    => Assert.That(Emitted("public static int F(string s) { try { return (int)Enum.Parse<Color>(s); } catch (ArgumentException) { return -1; } }"), Does.Contain("[]string{\"duplicate key\", \"unknown name\", \"argument out of range\"}"));

  /// <summary>One function serves every parse of an enum.</summary>
  [Test]
  public void TwoParses_ShareOneFunction()
    => Assert.That(Emitted("public static bool F(string a, string b) => Enum.Parse<Color>(a) == Enum.Parse<Color>(b);").Split("func plyParseColor(").Length, Is.EqualTo(2));

  [TestCase("go1.18"), TestCase("go1.27")]
  public void TheCases_AreWritten(string profile) {
    var translation = GoFixtures.Translate(PrototypeFixture.Import("Enums.cs", GoEnumCases.Source), Core.Backends.Go.GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    Assert.That(string.Join("\n", translation.Files!.Select(file => file.Content)), Does.Contain("plyTextOfPerm").And.Not.Contain("reflect"));
  }

}
