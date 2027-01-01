using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// What the PowerBASIC backend writes for each construct of the IR: the form, that the printed module
/// reads back to the text it was printed from, and the code of every construct it refuses.
/// </summary>
[TestFixture]
public sealed class PowerBasicEmitterTests {

  internal static string Emitted(string methods, PowerBasicProfile? profile = null) {
    var translation = PowerBasicFixtures.Snippet(methods, profile);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    var text = translation.Files!.Single().Content;
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("Snippet", text)), Is.EqualTo(text));
    return text;
  }

  internal static string Refused(string methods, PowerBasicProfile? profile = null) {
    var translation = PowerBasicFixtures.Snippet(methods, profile);
    Assert.That(translation.Files, Is.Null);
    return string.Join("\n", translation.Problems);
  }

  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void Fixture_IsWrittenAndReadBack_OrRefusedWithACodeOfTheBackend(string fixture) {
    foreach (var profile in PowerBasicProfile.All) {
      var translation = PowerBasicFixtures.Translate(PrototypeFixture.Imported(fixture), profile);
      if (translation.Files is null) {
        Assert.That(translation.Problems, Is.Not.Empty.And.All.Match("^error PLY12[5-8][0-9]: "));
        continue;
      }

      var file = translation.Files.Single();
      Assert.That(file.Path, Does.Match(@"^[A-Z0-9_]{1,8}\.BAS$"));
      Assert.That(PbPrinter.Print(PbSyntaxReader.Module(fixture, file.Content)), Is.EqualTo(file.Content));
    }
  }

  [TestCase("public static int F(int a, int b) => a + b;", "F& = a + b")]
  [TestCase("public static int F(int a, int b) => a - b;", "F& = a - b")]
  [TestCase("public static int F(int a, int b) => a * b;", "F& = PlyMul32&(a, b)")]
  [TestCase("public static int F(int a, int b) => checked(a + b);", "F& = PlyChk32&(a + b)")]
  [TestCase("public static int F(int a, int b) => checked(a * b);", "F& = PlyChk32&(a * b)")]
  [TestCase("public static int F(int a, int b) => a / b;", "F& = PlyDiv32&(a, b)")]
  [TestCase("public static int F(int a, int b) => a % b;", "F& = PlyRem32&(a, b)")]
  [TestCase("public static int F(int a) => a / 3;", "F& = a \\ 3")]
  [TestCase("public static int F(int a, int b) => a << b;", "SHIFT LEFT tmp, b AND 31")]
  [TestCase("public static int F(int a) => a << 35;", "SHIFT LEFT tmp, 3")]
  [TestCase("public static int F(int a, int b) => a >> b;", "F& = PlySar32&(a, b AND 31)")]
  [TestCase("public static int F(int a, int b) => a >>> b;", "SHIFT RIGHT tmp, b AND 31")]
  [TestCase("public static uint F(uint a, int b) => a >> b;", "SHIFT RIGHT tmp, b AND 31")]
  [TestCase("public static int F(int a) => -a;", "F& = PlyWrap32&(-a)")]
  [TestCase("public static int F(int a) => checked(-a);", "F& = PlyChk32&(-a)")]
  [TestCase("public static int F(int a) => ~a;", "F& = NOT a")]
  [TestCase("public static int F(int a, int b) => a & b | a ^ b;", "(a AND b) OR (a XOR b)")]
  [TestCase("public static uint F(uint a, uint b) => a + b;", "F??? = a + b")]
  [TestCase("public static uint F(uint a, uint b) => a * b;", "F??? = PlyMulU32???(a, b)")]
  [TestCase("public static uint F(uint a, uint b) => a / b;", "F??? = a \\ b")]
  [TestCase("public static bool F(uint a, uint b) => a < b;", "F% = a < b")]
  [TestCase("public static short F(short a, short b) => (short)(a * b);", "PlyWrap16%(PlyMul32&(CLNG(a), CLNG(b)))")]
  [TestCase("public static sbyte F(int a) => (sbyte)a;", "F% = PlyWrap8%(a)")]
  [TestCase("public static byte F(int a) => (byte)a;", "F? = PlyWrapU8?(a)")]
  [TestCase("public static ushort F(int a) => (ushort)a;", "F?? = PlyWrapU16??(a)")]
  [TestCase("public static int F(byte a) => ~a;", "NOT CLNG(a)")]
  public void Integers_AreWrittenWithHelpersWherePowerBasicWouldNotWrap(string methods, string expected)
    => Assert.That(Emitted(methods), Does.Contain(expected));

  [TestCase("public static int F(double d) => (int)d;", "PlySat#(d, -2147483648#, 2147483647#)")]
  [TestCase("public static int F(double d) => checked((int)d);", "PlyChkF#(d, -2147483648#, 2147483647#)")]
  [TestCase("public static double F(int a) => a;", "F# = a")]
  [TestCase("public static float F(double a) => (float)a;", "tmp = a")]
  [TestCase("public static double F(double a) => System.Math.Sqrt(a);", "tmp = SQR(a)")]
  [TestCase("public static double F(double a) => System.Math.Floor(a);", "tmp = INT(a)")]
  [TestCase("public static double F(double a) => System.Math.Ceiling(a);", "tmp = -INT(-a)")]
  [TestCase("public static double F(double a) => System.Math.Abs(a);", "F# = ABS(a)")]
  [TestCase("public static double F(double a, double b) => a + b * 2.5;", "F# = PlyAddD#(a, PlyMulD#(b, 2.5#))")]
  [TestCase("public static float F(float a, float b) => a + b * 2.5f;", "tmp = b * 2.5!")]
  [TestCase("public static float F(float a, float b) => a * b;", "F! = a * b")]
  public void Floats_AreKeptInTheirTypes(string methods, string expected)
    => Assert.That(Emitted(methods), Does.Contain(expected));

  [TestCase("public static string F(string a, string b) => a + b;", "F$ = a + b")]
  [TestCase("public static int F(string a) => a.Length;", "F& = LEN(a)")]
  [TestCase("public static char F(string a, int i) => a[i];", "F?? = PlyCharAt??(a, i)")]
  [TestCase("public static string F(string a, int i, int n) => a.Substring(i, n);", "F$ = PlySubstring$(a, i, n)")]
  [TestCase("public static int F(string a, string b) => a.IndexOf(b, System.StringComparison.Ordinal);", "F& = PlyIndexOf&(a, b, 0)")]
  [TestCase("public static bool F(string a, string b) => a == b;", "F% = a = b")]
  [TestCase("public static bool F(string a, string b) => string.CompareOrdinal(a, b) < 0;", "F% = (a < b) - (a > b) < 0")]
  [TestCase("public static bool F(string a, string b) => string.CompareOrdinal(a + b, a) > 0;", " < a) - (")]
  [TestCase("public static bool F(string a, string b) => string.CompareOrdinal(\"x\", a + b) <= 0;", "tmp = a + b\n  F% = (\"x\" < tmp) - (\"x\" > tmp) <= 0")]
  [TestCase("public static string F() => \"a\\\"b\\tc\";", "F$ = \"a\" + CHR$(34) + \"b\" + CHR$(9) + \"c\"")]
  public void Strings_AreWrittenAsPowerBasicStrings(string methods, string expected)
    => Assert.That(Emitted(methods), Does.Contain(expected));

  /// <summary>#3743: a string variable that the call on the right writes is read before that call.</summary>
  [Test]
  public void StringOrder_OfAVariableTheRightSideWrites_ReadsItFirst() {
    var text = Emitted("static string g = \"b\"; static string Set(string to, string give) { g = to; return give; } public static bool F() => string.CompareOrdinal(g, Set(\"z\", \"c\")) < 0;");
    Assert.That(text, Does.Match(@"(tmp\d*) = g\r?\n +(tmp\d*) = Set\$\(""z"", ""c""\)\r?\n +F% = \(\1 < \2\) - \(\1 > \2\) < 0"), text);
  }

  [Test]
  public void Loops_AreDoLoops_WithContinueAsAGoToBeforeTheStep() {
    var text = Emitted("public static int F(int n) { var s = 0; for (var i = 0; i < n; i++) { if (i == 3) continue; if (i == 7) break; s += i; } return s; }");
    Assert.That(text, Does.Contain("DO WHILE i < n").And.Contain("GOTO Continue").And.Contain("EXIT DO").And.Contain("Continue:"));
  }

  [Test]
  public void DoWhile_TestsAfterTheBody()
    => Assert.That(Emitted("public static int F(int n) { var s = 0; do { s++; } while (s < n); return s; }"), Does.Contain("LOOP WHILE s < n"));

  [Test]
  public void Switch_IsASelectCase()
    => Assert.That(Emitted("public static int F(int n) { switch (n) { case 1: return 10; case 2: case 3: return 20; default: return 0; } }"),
      Does.Contain("SELECT CASE n").And.Contain("CASE 2, 3").And.Contain("CASE ELSE"));

  [Test]
  public void ArrayParameters_AreTouchedOnEntry() {
    var text = Emitted("public static int F(int[] a) { var s = 0; foreach (var x in a) s += x; return s; }");
    Assert.That(text, Does.Contain("FUNCTION F&(a() AS LONG)").And.Contain("bound = UBOUND(a)"));
  }

  [Test]
  public void NewArrays_AreRedimmedFromZero()
    => Assert.That(Emitted("public static int F(int n) { var a = new int[n]; a[0] = 1; return a.Length; }"), Does.Contain("REDIM a(0 TO n - 1)"));

  [Test]
  public void Throw_RaisesTheErrorOfItsTrap()
    => Assert.That(Emitted("public static int F(int a) { if (a < 0) throw new System.ArgumentOutOfRangeException(); return a; }"), Does.Contain("ERROR 5"));

  [Test]
  public void NumericTables_AreReadFromDataLines() {
    var text = Emitted("private static readonly int[] T = { 1, 2, 3 }; private static readonly double[] D = { 0.1, -2.5, 1e300 }; public static double F(int i) => T[i] + D[i];");
    Assert.That(text, Does.Contain("DATA 1, 2, 3").And.Contain("DATA 0.1, -2.5, 1E+300").And.Contain("READ T(PlyIndex)").And.Contain("RESTORE"));
  }

  [Test]
  public void TablesWithoutAnExactDecimal_AreAssignedElementByElement() {
    var text = Emitted("private static readonly double[] D = { -0.0, 1.0 }; public static double F(int i) => D[i];");
    Assert.That(text, Does.Not.Contain("DATA").And.Contain("D(0) ="));
  }

  [TestCase("public struct P { public int X; } public static void F(P p) { }", PowerBasicEmitter.TypeUnsupported)]
  [TestCase("private static int[] G = new int[2]; public static int[] F() => G;", PowerBasicEmitter.Inexpressible)]
  public void Unsupported_IsRefusedWithItsCode(string methods, string code)
    => Assert.That(Refused(methods), Does.Contain(code));

  [Test]
  public void Pb36_GetsThePb35Text_UnderItsOwnHeader()
    => Assert.That(Emitted("public static int F(int a) => a;", PowerBasicProfile.Pb36).Replace("powerbasic/pb36 (PowerBASIC 3.6 (experimental))", "powerbasic/pb35 (PowerBASIC 3.5 for DOS)", StringComparison.Ordinal),
      Is.EqualTo(Emitted("public static int F(int a) => a;")));

}
