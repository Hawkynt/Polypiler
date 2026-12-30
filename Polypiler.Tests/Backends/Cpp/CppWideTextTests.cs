using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The strings of a module whose units may be above U+00FF are <c>std::u16string</c>, those of any other <c>std::string</c> (#4078).</summary>
[TestFixture]
public sealed class CppWideTextTests {

  private static IrModule Module(string members) => Legalize(ImportCSharp("using System; using System.Collections.Generic; public static class C { " + members + " }"), CppProfile.Cpp20);

  private static string Emitted(string members) => string.Concat(CppEmitter.Emit(Module(members), CppProfile.Cpp20).Select(file => file.Content));

  [TestCase("public static string F() => \"\\u0100\";", TestName = "a constant of U+0100")]
  [TestCase("private static readonly string[] _t = { \"a\", \"\\u20AC\" }; public static string F(int n) => _t[n];", TestName = "a table of texts")]
  [TestCase("public static string F(int n) => ((char)(n & 0x1FF)).ToString();", TestName = "a unit of nine bits")]
  [TestCase("public static string F(int n) => new string((char)n, 3);", TestName = "a unit repeated")]
  [TestCase("public static int F(string s, int n) => s.IndexOf((char)n);", TestName = "a unit searched")]
  [TestCase("public static string F(string s, char c) => s.Replace('a', c);", TestName = "a unit put in place of another")]
  [TestCase("public static string F(char[] a) => new string(a);", TestName = "an array of the caller")]
  [TestCase("public static string F(int n) { var a = new char[2]; a[1] = (char)n; return new string(a); }", TestName = "a unit stored into an array")]
  [TestCase("public static string F(int n) { var a = new[] { 'a', (char)n }; return new string(a); }", TestName = "an array made of units")]
  [TestCase("public static string F(int n) { var a = new char[3]; a[0]++; for (var i = 0; i < n; ++i) a[0]++; return new string(a); }", TestName = "an element counted up")]
  [TestCase("private static string _s = ((char)0x141).ToString(); public static int F(int n) => _s[0] + n;", TestName = "a unit of a global")]
  [TestCase("public static string F(int n) { Func<int, string> f = k => ((char)k).ToString(); return f(n); }", TestName = "a unit in a lambda")]
  [TestCase("public enum E { A, \u0416 } public static string F(int n) => ((E)n).ToString();", TestName = "a name of an enumeration")]
  [TestCase("private static string _s = \"\\u20AC\"; public static int F(int n) { _s += n; return _s.Length; }", TestName = "a constant of a global")]
  [TestCase("public static string F(int n) { var l = new List<char>(); l.Add((char)n); return new string(l.ToArray()); }", TestName = "a unit added to a list")]
  [TestCase("private static IEnumerable<char> U(int n) { yield return (char)n; } public static string F(int n) { var a = new char[1]; foreach (var c in U(n)) a[0] = c; return new string(a); }", TestName = "a unit of an iterator")]
  [TestCase("public static string F(int n) { var a = new char[2]; Action<int> f = k => a[0] = (char)k; f(n); return new string(a); }", TestName = "a unit stored in a lambda")]
  [TestCase("public static string F(int n) { var a = new char[2]; var m = new Dictionary<int, char[]> { [1] = a }; m[1][0] = (char)n; return new string(a); }", TestName = "an array in a map")]
  public void AModuleThatCanMakeAWideUnit_HasWideStrings(string members) => Assert.That(Emitted(members), Does.Contain("std::u16string").And.Not.Contain("std::string "));

  [TestCase("public static string F() => \"\\u00FF\";", TestName = "a constant of U+00FF")]
  [TestCase("public static string F(int n) => ((char)(n & 0xFF)).ToString();", TestName = "a unit of eight bits")]
  [TestCase("public static string F(byte[] a) { var c = new char[a.Length]; for (var i = 0; i < c.Length; ++i) c[i] = (char)a[i]; return new string(c); }", TestName = "the bytes of an array")]
  [TestCase("public static string F(string s) { var c = s.ToCharArray(); c[0] = c[1]; return new string(c, 0, 2); }", TestName = "the units of a text")]
  [TestCase("public static string F(string s, int n) => ((char)(s[n] & 0x5F)).ToString();", TestName = "a unit of a text changed")]
  [TestCase("private static readonly ushort[] _t = { 0, 0xC0C1, 0xC181 }; public static int F(string s, int n) => s[n] ^ _t[n];", TestName = "a table of other numbers of 16 bits")]
  [TestCase("private static string _s = ((char)65).ToString(); public static int F(int n) => _s[0] + n;", TestName = "a byte of a global")]
  [TestCase("private static int _k; public static int F(string s, int n) { _k += n; return s[_k]; }", TestName = "a global without a value")]
  [TestCase("public static string F(int n) { if (n < 0 || n > 9) return \"\"; return ((char)(48 + n)).ToString(); }", TestName = "a digit a condition bounds")]
  [TestCase("public static string F(string s, int n) => s.PadLeft(n) + n + s.Trim();", TestName = "texts of the caller")]
  [TestCase("public enum E { A, B } public static string F(int n) => ((E)n).ToString();", TestName = "names of an enumeration in ASCII")]
  [TestCase("public static string F(int n) { var l = new List<char>(); l.Add((char)(n & 127)); return new string(l.ToArray()); }", TestName = "a byte added to a list")]
  public void AModuleWhoseUnitsAreBytes_KeepsItsStrings(string members) => Assert.That(Emitted(members), Does.Contain("std::string").And.Not.Contain("u16string").And.Not.Contain("char16_t"));

  /// <summary>The digits of a <c>BigInt</c> come from a function whose radix is a parameter, which every call gives as a constant.</summary>
  [Test]
  public void TheTextOfABigInt_IsMadeOfBytes() {
    var imported = JavaScriptFrontend.Import("big.js", "/** @param {bigint} a @returns {string} */\nexport function text(a) { return '<' + a.toString(36) + '>'; }\n");
    Assert.That(imported.Diagnostics, Is.Empty);
    var source = string.Concat(CppEmitter.Emit(Legalize(imported.Module!, CppProfile.Cpp20), CppProfile.Cpp20).Select(file => file.Content));
    Assert.That(source, Does.Contain("std::string").And.Not.Contain("u16string"));
  }

  private const string Tag = "public sealed class Tag { public string Icon; public string Name; public Tag(string icon, string name) { this.Icon = icon; this.Name = name; } } ";

  [TestCase(Tag + "public static int F(int n) { var t = new Tag(\"\\u20AC\", \"a\"); return t.Name.Length + n; }", TestName = "carried: a field")]
  [TestCase("private static readonly List<string> _all = new List<string>(); public static int F(int n) { _all.Add(\"\\u20AC\"); return _all.Count + n; }", TestName = "carried: a list")]
  [TestCase("public static int F(int n) { var s = n > 3 ? \"\\u20AC\" : \"a\"; if (s == \"a\" || s.Length == 0) return 1; Console.WriteLine(s + n); return 2; }", TestName = "carried: compared with ASCII, tested for none, joined, written")]
  [TestCase("public static int F(int n) { if (n > 3) throw new InvalidOperationException(\"\\u20AC\"); return n; }", TestName = "carried: a message nobody reads")]
  [TestCase("private static string _s = \"\\u20AC\"; public static void F(int n) { if (n > 3) _s = \"b\"; Console.WriteLine(_s); }", TestName = "carried: a global")]
  [TestCase("private static readonly string[] _t = { \"\\u20AC\", \"a\" }; public static void F(int n) => Console.WriteLine(_t[n]);", TestName = "carried: a table")]
  public void AWideTextThatIsOnlyCarried_IsUtf8(string members) => Assert.That(Emitted(members), Does.Contain("\\342\\202\\254").And.Not.Contain("u16string"));

  [TestCase("public static int F(int n) { var s = n > 3 ? \"\\u20AC\" : \"a\"; return s.Length; }", TestName = "read: the length")]
  [TestCase(Tag + "public static int F(int n) { var t = new Tag(\"\\u20AC\", \"a\"); return t.Icon[0] + n; }", TestName = "read: a unit of a field")]
  [TestCase(Tag + "public static int F(int n) { var t = new Tag(\"\\u20AC\", \"a\"); t.Name = t.Icon; return t.Name[0] + n; }", TestName = "read: a unit after another field")]
  [TestCase("public static int F(int n) { var s = \"\\u20AC\" + n; return s.Length; }", TestName = "read: the length of a joined text")]
  [TestCase("public static bool F(string s) => s == \"\\u20AC\";", TestName = "read: compared with a text of the caller")]
  [TestCase("private static readonly string[] _t = { \"\\u20AC\", \"a\" }; public static int F(int n) { var s = 0; foreach (var t in _t) s += t.Length; return s + n; }", TestName = "read: a table walked")]
  [TestCase("public static int F(int n) { try { if (n > 3) throw new InvalidOperationException(\"\\u20AC\"); return n; } catch (InvalidOperationException e) { return e.Message.Length; } }", TestName = "read: a message")]
  [TestCase("public static int F(int n) { Console.WriteLine(\"\\uD800\" + n); return n; }", TestName = "carried: half of a pair has no UTF-8")]
  [TestCase("public static int F(int n) { var map = new Dictionary<string, int> { [\"\\u20AC\"] = 1 }; return map.Count + n; }", TestName = "read: a key")]
  [TestCase("public static void F(int n) { var s = n > 3 ? \"\\u20AC\" : \"a\"; Console.WriteLine(s + \"\\u00E9\"); }", TestName = "read: joined to a constant whose units are bytes")]
  public void AWideTextThatIsLookedInto_IsWide(string members) => Assert.That(Emitted(members), Does.Contain("std::u16string"));

  /// <summary>A caller of the module reads the name a unit per byte, as any other text of units up to U+00FF.</summary>
  [Test]
  public void ACarriedTextOfBytes_KeepsAUnitPerByte()
    => Assert.That(Emitted(Tag + "public static Tag F() => new Tag(\"\\u20AC\", \"Vigen\\u00E8re\");"), Does.Contain("\"Vigen\\350re\"").And.Contain("\\342\\202\\254").And.Not.Contain("u16string"));

  [TestCase("a\"\\", "u\"a\\\"\\\\\"", TestName = "wide: ASCII")]
  [TestCase("\u00E9\u20AC", "u\"\\351\\u20AC\"", TestName = "wide: characters")]
  [TestCase("\uD83D\uDE00x", "u\"\\U0001F600x\"", TestName = "wide: a pair")]
  [TestCase("a\0\u20AC", "std::u16string(u\"a\\000\\u20AC\", 3)", TestName = "wide: a NUL")]
  public void AWideLiteral_NamesItsCharacters(string text, string expected) => Assert.That(CppNaming.Literal(text, isWide: true), Is.EqualTo(expected));

  // Halves of pairs are no text an attribute can hold.
  [Test]
  public void HalfOfAPair_IsItsNumber() => Assert.Multiple(() => {
    Assert.That(CppNaming.Literal("\uD800" + "abc", isWide: true), Is.EqualTo("u\"\\xD800\" u\"abc\""));
    Assert.That(CppNaming.Literal("\uDC00" + "x", isWide: true), Is.EqualTo("u\"\\xDC00x\""));
    Assert.That(CppNaming.Literal("x\uDBFF", isWide: true), Is.EqualTo("u\"x\\xDBFF\""));
  });

  [Test]
  public void AForeignFunction_TakesAWideTextInItsEncoding() {
    var source = Emitted("[System.Runtime.InteropServices.DllImport(\"a\", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int W(string s); [System.Runtime.InteropServices.DllImport(\"a\", CharSet = System.Runtime.InteropServices.CharSet.Ansi)] private static extern int A(string s); public static int F(int n) { var s = \"\\u20AC\" + n; return W(s) + A(s); }");
    Assert.That(source, Does.Contain("(s.c_str())").And.Contain("(ply_to_utf8<false>(s).c_str())"));
  }

  private const string Texts = """
    using System;
    using System.Collections.Generic;
    public static class Texts {
      private const string Greek = "αβγ-δ";
      private static readonly string[] _names = { "Ä", "Ж", "\uD83D\uDE00x", "\uD800" + "abc" };
      private static int Hash(string s) { var h = 17; for (var i = 0; i < s.Length; ++i) h = unchecked(h * 31 + s[i]); return h; }
      private static string Of(int n) { var a = new char[3]; a[0] = (char)n; a[1] = 'A'; a[2] = (char)(n * 257); return new string(a); }
      public static int FromArray(int n) => Hash(Of(n));
      public static int FromPart(int n) { var a = new[] { 'x', (char)n, 'y', '\u20AC' }; return Hash(new string(a, 1, 3)); }
      public static int FromUnit(int n) => Hash(((char)n).ToString() + "é");
      public static int Repeated(int n) => Hash(new string((char)n, 4));
      public static int Units(int n) { var sum = 0; foreach (var c in Of(n).ToCharArray()) sum = sum * 7 + c; return sum; }
      public static int Names(int n) => Hash(_names[n & 3]);
      public static int Switched(int n) => (_names[n & 3]) switch { "Ä" => 1, "Ж" => 2, "\uD83D\uDE00x" => 3, _ => 4 };
      public static int Compared(int n) => string.CompareOrdinal(Of(n), "\u0141") < 0 ? -1 : string.CompareOrdinal(Of(n), "\u0141") > 0 ? 1 : 0;
      public static int Same(int n) => Of(n) == "\u0141A\u4241" ? 1 : 0;
      public static int Found(int n) => Greek.IndexOf((char)n) * 100 + Greek.LastIndexOf('γ') * 10 + Greek.IndexOf("γ-", StringComparison.Ordinal);
      public static int FoundInAscii(int n) { var s = "xA" + n; return s.IndexOf((char)(n + 0x100)); }
      public static int Has(int n) => (Greek.Contains('β') ? 1 : 0) + (Greek.StartsWith('α') ? 2 : 0) + (Greek.EndsWith("δ", StringComparison.Ordinal) ? 4 : 0) + (Of(n).Contains("A", StringComparison.Ordinal) ? 8 : 0);
      public static int Replaced(int n) => Hash(Greek.Replace('β', (char)n)) ^ Hash(Greek.Replace("γ-", "→" + n));
      public static int Split(int n) { var sum = 0; foreach (var part in (Greek + "-" + Of(n)).Split('-')) sum = sum * 3 + Hash(part); return sum; }
      public static int Joined(int n) => Hash(string.Join("·→", new[] { "a", Of(n), Greek }));
      public static int Trimmed(int n) => Hash(("\u2003\u00A0\u0085 " + Of(n) + "\u3000\uFEFF\u2029").Trim()) ^ Hash(("\u2003" + n + "\u3000").TrimStart()) ^ Hash((n + "\u3000\u00A0").TrimEnd());
      public static int Blank(int n) => ("\u2003\u00A0" + new string(' ', n & 3)).Trim().Length;
      public static int Padded(int n) => Hash(Greek.PadLeft(9, (char)n)) ^ Hash(Greek.PadRight(8, '→'));
      public static int Part(int n) => Hash(Greek.Substring(1, 3)) ^ Hash(Greek.Substring(n & 3));
      public static int Numbers(int n) => Hash(n + "→" + n.ToString("X4") + (n * 0.5) + (n > 70));
      public static int Parsed(int n) => int.Parse(" " + n + " ") + (int)double.Parse(n + ".5");
      public static int Refused(int n) { try { return int.Parse(n + "\u0663"); } catch (FormatException) { return -1; } }
      public static int Named(int n) => (int)double.Parse(double.IsNaN(double.Parse("\u2003NaN\u00A0")) ? "" + n : "1");
      public static int Message(int n) { try { throw new InvalidOperationException(Of(n) + "\uD83D\uDE00→é"); } catch (InvalidOperationException e) { return Hash(e.Message); } }
      public static int ConstantMessage(int n) { try { throw new ArgumentException("→é" + "\uDC00"); } catch (ArgumentException e) { return Hash(e.Message) + n; } }
      public static int Listed(int n) { var list = new List<string> { Greek, Of(n) }; list.Add("→"); return Hash(list[n & 1]) + list.IndexOf("→"); }
      public static int Mapped(int n) { var map = new Dictionary<string, int> { ["ж"] = 5, ["6"] = 7 }; map[Of(n)] = n; return map["ж"] * 100 + map[Of(n)]; }
    }
    """;

  /// <summary>What .NET 10 gives for 65, 233, 256, 321, 8364, 55357 and 65533.</summary>
  private const string DotNet = """
    FromArray: 587632 792256 754734 833904 8598662 53711976 63550440
    FromPart: 581027 742475 764578 827043 8556366 53716639 63495775
    FromUnit: 18585 23793 24506 26521 275854 1732637 2048093
    Repeated: 17700817 22872529 23580561 25581521 273177233 1719809745 2033067729
    Units: 20345 71753 13255 33145 462687 2718385 3276337
    Names: 1573 1573 723 1573 723 1573 1573
    Switched: 2 2 1 2 1 2 2
    Compared: -1 -1 -1 1 1 1 1
    Same: 0 0 0 1 0 0 0
    Found: -78 -78 -78 -78 -78 -78 -78
    FoundInAscii: -1 -1 -1 -1 -1 -1 -1
    Has: 15 15 15 15 15 15 15
    Replaced: 1107378956 37437843 46970235 48288475 1244203093 781847746 1522665123
    Split: 13595842 13800466 13762944 13842114 21606872 66720186 76558650
    Joined: -858657880 238809688 1681468714 -143660632 -1004344878 -1612494928 529709104
    Trimmed: 564615055 744978017 709805201 784718961 -844593607 -1004722913 -95117319
    Blank: 0 0 0 0 0 0 0
    Padded: 1337740354 -1104102846 828468226 202116162 -2143364350 82087746 -1741766846
    Part: 45977314 45977314 1389696179 45977314 1389696179 45977314 45977314
    Numbers: -808730946 2052119494 1347961428 -2115452463 1060531085 -742171948 58947362
    Parsed: 130 466 512 642 16728 110714 131066
    Refused: -1 -1 -1 -1 -1 -1 -1
    Named: 65 233 256 321 8364 55357 65533
    Message: -1066331734 -1070331654 -1362948248 -1262234710 1354421184 -1030458718 1141821986
    ConstantMessage: 8828889 8829057 8829080 8829145 8837188 8884181 8894357
    Listed: 587634 792258 1388517610 833906 1388517610 53711978 63550442
    Mapped: 565 733 756 821 8864 55857 66033
    """;

  [Test, Category("Slow")]
  public void EveryOperation_GivesTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(Texts, "texts", DotNet, [65, 233, 256, 321, 8364, 55357, 65533], standard);

  private const string Units = """
    function hash(s) { let h = 17; for (let i = 0; i < s.length; ++i) h = (Math.imul(h, 31) + s.charCodeAt(i)) | 0; return h; }
    function of(n) { return String.fromCharCode(n) + "A" + String.fromCharCode((n * 257) & 0xFFFF); }
    export function made(n) { return hash(of(n | 0)); }
    export function several(n) { return hash(String.fromCharCode(n | 0, 65, 0x20AC)); }
    export function greek(n) { return /^[\u0370-\u03FF]+$/.test(String.fromCharCode(n | 0) + "\u03B1") ? 1 : 0; }
    export function anyWide(n) { return /[^\x00-\xFF]/.test(of(n | 0)) ? 1 : 0; }
    export function notDigit(n) { return /^[^0-9]*$/.test("a" + String.fromCharCode(n | 0)) ? 1 : 0; }
    export function walked(n) { return /^(\u20AC|A)+[\u0100-\u0200]?x$/.test("A" + String.fromCharCode(n | 0) + "x") ? 1 : 0; }
    export function word(n) { return /\w\u20AC\s/.test("a\u20AC" + String.fromCharCode(n | 0)) ? 1 : 0; }
    export function folded(n) { return /^[a-z\-]+$/i.test(String.fromCharCode(n | 0)) ? 1 : 0; }
    export function parsed(n) { return parseInt("\uFEFF\u2003" + (n | 0) + "\u20AC", 10) | 0; }
    export function real(n) { return (parseFloat("\u3000" + (n | 0) + ".5\u0665") * 2) | 0; }
    export function number(n) { return Number("\uFEFF" + (n | 0) + "\u2029") | 0; }
    export function noNumber(n) { return isNaN(Number((n | 0) + "\u0661")) ? 1 : 0; }
    export function trimmed(n) { return hash(("\uFEFF\u0085\u3000 " + of(n | 0) + "\u1680\u00A0").trim()); }
    export function text(n) { return hash((n | 0).toString(16) + "\u2192" + (n | 0) + ((n | 0) / 4).toFixed(2) + ((n | 0) > 66)); }
    """;

  /// <summary>What node gives for the numbers of <see cref="GivesTheValuesOfNode"/>.</summary>
  private const string NodeUnits = """
    made: 519424 587632 792256 754734 833904 1481134 8392820 8598662 53711976 63550440
    several: 525475 579291 740739 762842 825307 1439386 8392221 8554630 53714903 63494039
    greek: 0 0 0 0 0 1 0 0 0 0
    anyWide: 1 1 1 1 1 1 1 1 1 1
    notDigit: 1 1 1 1 1 1 1 1 1 1
    walked: 0 1 0 1 1 0 0 1 0 0
    word: 1 0 0 0 0 0 1 0 0 0
    folded: 0 1 0 0 0 0 0 0 0 0
    parsed: 9 65 233 256 321 960 8195 8364 55357 65533
    real: 19 131 467 513 643 1921 16391 16729 110715 131067
    number: 9 65 233 256 321 960 8195 8364 55357 65533
    noNumber: 1 1 1 1 1 1 1 1 1 1
    trimmed: 179660925 179729133 179933757 179896235 179975405 180622635 187534321 187740163 232853477 242691941
    text: -1407482187 1010747642 -1118476137 -1219159523 283719050 1705933726 906751267 -397918548 92289500 1898743529
    """;

  private const string Latin = """
    function hash(s) { let h = 17; for (let i = 0; i < s.length; ++i) h = (Math.imul(h, 31) + s.charCodeAt(i)) | 0; return h; }
    export function trimmed(n) { return hash(("\u00A0\t " + (n | 0) + " \u00A0\u0085").trim()); }
    export function start(n) { return hash(("\u00A0\t " + (n | 0) + " \u00A0").trimStart()); }
    export function end(n) { return hash(("\u00A0\t " + (n | 0) + " \u00A0").trimEnd()); }
    export function blank(n) { return "\u00A0 \t".trim().length + (n | 0); }
    export function masked(n) { return hash(String.fromCharCode(n & 0xFF) + "\u00E9"); }
    """;

  private const string NodeLatin = """
    trimmed: 17433789 538180469 -612194300 -610257885 -584548252 -409109053 -819312929 -764854981 -1478525055 319577376
    start: 562376 17360656 534441121 534503586 535332929 540992258 -442071450 -440314742 922136964 1811424261
    end: 20476115 634759525 -1797295060 -1797294995 -1797294132 -1797288243 118605051 118606879 -620867825 -619942448
    blank: 9 65 233 256 321 960 8195 8364 55357 65533
    masked: 16849 18585 23793 16570 18585 22522 16663 21902 18461 24413
    """;

  [TestCase(Units, NodeUnits, CppStandard.Cpp17), TestCase(Units, NodeUnits, CppStandard.Cpp20), TestCase(Units, NodeUnits, CppStandard.Cpp23), TestCase(Latin, NodeLatin, CppStandard.Cpp20), Category("Slow")]
  public void RegularExpressionsNumbersAndTrims_GiveTheValuesOfNode(string program, string node, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var imported = JavaScriptFrontend.Import("texts.js", program.ReplaceLineEndings("\n"));
    Assert.That(imported.Diagnostics, Is.Empty);
    var expected = node.ReplaceLineEndings("\n");
    var calls = string.Concat(expected.Split('\n').Select(line => line.Split(':')[0]).Select(name => string.Create(CultureInfo.InvariantCulture,
      $"  std::cout << \"{name}:\";\n  for (const int n : {{9, 65, 233, 256, 321, 960, 8195, 8364, 55357, 65533}})\n    std::cout << ' ' << texts::{CppNaming.Snake(name)}(n);\n  std::cout << '\\n';\n")));
    var output = CompileAndRun(Legalize(imported.Module!, profile), profile, $"#include \"texts.hpp\"\n#include <iostream>\n\nint main() {{\n{calls}}}\n",
      flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output.TrimEnd(), Is.EqualTo(expected));
  }

  [Test, Category("Slow")]
  public void AWideOutput_IsUtf8() {
    var module = Module("public static void F(int n) { Console.WriteLine(\"\\u20AC\\u00E9\" + n); Console.WriteLine(\"\\uD83D\\uDE00\" + (char)0xD83D); }");
    var output = CompileAndRun(module, CppProfile.Cpp20, "#include \"c.hpp\"\n\nint main() { c::f(7); }\n");
    Assert.That(output, Is.EqualTo("\u20AC\u00E97\n\uD83D\uDE00\uFFFD\n"));
  }

}
