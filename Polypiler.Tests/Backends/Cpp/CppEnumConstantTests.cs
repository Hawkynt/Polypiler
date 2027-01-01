using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A constant of an enumeration is its member, whatever integer is below it: an <c>enum class</c> takes no number (#4223).</summary>
[TestFixture]
public sealed class CppEnumConstantTests {

  private static string Written(string enumeration, string body)
    => string.Concat(CppEmitter.Emit(Legalize(ImportCSharp($"public enum Level : {enumeration} public static class Host {{ {body} }}"), CppProfile.Cpp20), CppProfile.Cpp20).Select(file => file.Content));

  [Test]
  public void EveryPlace_TakesTheMember([Values("sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong")] string underlying) {
    var text = Written(underlying + " { None = 0, One = 1, Three = 3 }", """
      static readonly Level[] Steps = { Level.One, Level.Three };
      static int G(int n, Level level) => level == Level.One ? n : 0;
      public static int Passed(int n) => G(n, Level.Three);
      public static Level Returned(int n) { if (n > 2) return Level.Three; return Level.One; }
      public static Level Assigned(int n) { Level l = Level.One; if (n > 2) l = Level.None; return l; }
      public static void Stored(Level[] a) { a[0] = Level.Three; }
      public static Level Read(int n) => Steps[n & 1];
      """);
    Assert.Multiple(() => {
      foreach (var part in new[] { "g(n, Level::Three)", "return Level::Three;", "return Level::One;", "Level l = Level::One;", "l = Level::None;", "= Level::Three;", "ply_c_steps = {Level::One, Level::Three};" })
        Assert.That(text, Does.Contain(part));
    });
  }

  [TestCase("sbyte", "(Level)(-128)", "static_cast<Level>(-128)")]
  [TestCase("byte", "(Level)255", "static_cast<Level>(255u)")]
  [TestCase("short", "(Level)(-32768)", "static_cast<Level>(-32768)")]
  [TestCase("ushort", "(Level)65535", "static_cast<Level>(65535u)")]
  [TestCase("int", "(Level)(-7)", "static_cast<Level>(-7)")]
  [TestCase("ulong", "(Level)7", "static_cast<Level>(7ULL)")]
  [TestCase("byte", "default", "Level::None")]
  public void AValueWithoutAMember_IsACastOfItsNumber(string underlying, string value, string text)
    => Assert.That(Written(underlying + " { None = 0, One = 1 }", $"static int G(int n, Level level) => level == Level.One ? n : 0; public static int F(int n) => G(n, {value});"), Does.Contain($"g(n, {text})"));

  [Test]
  public void ANumberBesideIt_StaysANumber()
    => Assert.That(Written("byte { One = 1 }", "static int G(int n, byte b, Level level) => level == Level.One ? n + b : 0; public static int F(int n) => G(n, 1, Level.One);"), Does.Contain("g(n, 1u, Level::One)"));

  /// <summary>Test design of #4223, 1 to 4.</summary>
  private const string Program = """
    public enum LevelB : byte { None = 0, One = 1, Three = 3, Top = 255 }
    public enum LevelS : sbyte { Low = -128, One = 1 }
    public enum LevelU : ushort { One = 1, Top = 65535 }
    public enum LevelH : short { Low = -32768, One = 1 }
    public enum LevelI { One = 1, Low = -5 }
    public enum LevelL : long { One = 1, Big = 1L << 40 }
    public enum LevelQ : ulong { One = 1, Big = 1UL << 63 }
    public sealed class Box {
      public LevelB Level;
      public LevelB[] All = new LevelB[2];
      public Box(LevelB level) { this.Level = level; }
      public int Get(LevelB x) => (int)this.Level * 2 + (int)x;
    }
    public static class Levels {
      const LevelB Kept = LevelB.Three;
      static readonly LevelB[] Table = { LevelB.One, LevelB.Three };
      public static int F(int n) => G(n, LevelB.One);
      public static int G(int n, LevelB level) => level switch { LevelB.One => n, LevelB.Three => n * 3, _ => 0 };
      public static int H(int n, LevelB level = LevelB.Three) => G(n, level);
      public static int F2(int n) => H(n) + H(n, Kept);
      public static int F3(int n) => G(n, n > 2 ? LevelB.One : LevelB.Three);
      public static LevelB R(int n) { if (n == 1) return LevelB.One; return LevelB.Top; }
      public static int F4(int n) => (int)R(n);
      public static int S(LevelS a, LevelU b, LevelH c, LevelI d, LevelL e, LevelQ f) => (int)a + (int)b + (int)c + (int)d + (int)((long)e >> 38) + (int)((ulong)f >> 60);
      public static int F5(int n) => n + S(LevelS.Low, LevelU.Top, LevelH.Low, LevelI.Low, LevelL.Big, LevelQ.Big);
      public static int F6(int n) { var b = new Box(LevelB.Three); b.Level = LevelB.One; b.All[1] = LevelB.Three; return b.Get(LevelB.Top) + (int)b.All[1] + (int)Table[n & 1]; }
      public static int F7(int n) { LevelB l = LevelB.One; if (n > 1) l = LevelB.Three; if (l == LevelB.One) return 5; return l < LevelB.Top ? 6 : 7; }
      public static int F8(int n) => G(n, (LevelB)3) + G(n, (LevelB)7) + G(n, default) + G(n, (LevelB)n);
      public static int F9(int n) => G(n, LevelB.One | (LevelB)2);
      static LevelB _state = LevelB.One;
      public static int F10(int n) { var f = LevelB.One; if (n > 0) f |= (LevelB)4; if (n > 1) f &= ~LevelB.One; f ^= LevelB.Three; return (int)f; }
      public static int F11(int n) { _state = LevelB.Three; if (n > 2) _state = LevelB.None; return (int)_state; }
      public static int F12(int n) { var l = new System.Collections.Generic.List<LevelB>(); l.Add(LevelB.Three); l.Add(n > 0 ? LevelB.Top : LevelB.None); l[0] = LevelB.One; return (int)l[0] * 1000 + (int)l[1] + l.Count; }
      public static int F13(int n) { switch ((LevelB)(n & 3)) { case LevelB.None: return 10; case LevelB.One: return 11; case LevelB.Three: return 13; default: return 99; } }
      public static int F14(int n) { var a = new LevelB[] { LevelB.One, LevelB.Three, (LevelB)n }; int s = 0; foreach (var x in a) s = s * 256 + (int)x; return s; }
      public static int F15(int n) { var d = new System.Collections.Generic.Dictionary<LevelB, int>(); d[LevelB.One] = 7; d[LevelB.Three] = n; return d[LevelB.Three] + d[LevelB.One] + (d.ContainsKey(LevelB.Top) ? 1 : 0); }
      public static int F16(int n) { LevelB? q = n > 1 ? LevelB.Three : null; return (int)(q ?? LevelB.One); }
      public static int F17(int n) { var t = (LevelB.One, n); t.Item1 = LevelB.Three; return (int)t.Item1 + t.Item2; }
      static LevelS Neg(int n) => n > 0 ? LevelS.Low : (LevelS)(-7);
      public static int F18(int n) => (int)Neg(n) + (int)(LevelH)(-3) + (int)(LevelU)77;
      public static int F19(int n) { LevelL x = LevelL.Big; LevelQ y = (LevelQ)5; if (n > 1) { x = LevelL.One; y = LevelQ.Big; } return (int)((long)x >> 36) + (int)((ulong)y >> 60) + (int)((ulong)y & 7); }
    }
    """;

  private const string DotNet = """
    F: 0 1 2 3 7 255
    F2: 0 6 12 18 42 1530
    F3: 0 3 6 3 7 255
    F4: 255 1 255 255 255 255
    F5: 32646 32647 32648 32649 32653 32901
    F6: 261 263 261 263 263 263
    F7: 5 5 6 6 6 6
    F8: 0 4 6 18 21 765
    F9: 0 3 6 9 21 765
    F10: 2 6 7 7 7 7
    F11: 3 3 3 0 0 0
    F12: 1002 1257 1257 1257 1257 1257
    F13: 10 11 99 13 13 13
    F14: 66304 66305 66306 66307 66311 66559
    F15: 7 8 9 10 14 262
    F16: 1 1 3 3 3 3
    F17: 3 4 5 6 10 258
    F18: 67 -54 -54 -54 -54 -54
    F19: 21 21 8 8 8 8
    """;

  [Test, Category("Slow")]
  public void Enumerations_GiveTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(Program, "levels", DotNet, [0, 1, 2, 3, 7, 255], standard);

}
