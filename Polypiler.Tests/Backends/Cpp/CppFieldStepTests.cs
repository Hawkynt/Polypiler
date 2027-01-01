using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The step of a field is the operator on it (#4598). Every function gives the values of the interpreter; g++ and the
/// sanitizers see an order that is left open and a counter that overflows.
/// </summary>
[TestFixture]
public sealed class CppFieldStepTests {

  /// <summary>Test design 1 to 3, 6 and 7: every type and direction, every object, two steps in one expression.</summary>
  private const string Stepped = """
    using System;
    public sealed class Box {
      public double D; public float F; public int I; public uint U; public long L; public ulong W; public Box Next;
      public Box(int n) { D = n + 0.5; F = n; I = n; U = (uint)n; L = n; W = (ulong)n; }
      public double Mine() => Stepped.UpD(this) * 10 + D;
    }
    public static class Stepped {
      public static double UpD(Box o) { var v = o.D; var w = v + 1; o.D = w; return v; }
      private static double DownD(Box o) { var v = o.D; var w = v - 1; o.D = w; return w; }
      private static float UpF(Box o) { var v = o.F; var w = v + 1; o.F = w; return w; }
      private static int UpI(Box o) { var v = o.I; var w = v + 1; o.I = w; return v; }
      private static int NextI(Box o) { var v = o.I; var w = v + 1; o.I = w; return w; }
      private static int DownI(Box o) { var v = o.I; var w = v - 1; o.I = w; return v; }
      private static int LessI(Box o) { var v = o.I; var w = v - 1; o.I = w; return w; }
      private static uint UpU(Box o) { var v = o.U; var w = v + 1; o.U = w; return v; }
      private static uint DownU(Box o) { var v = o.U; var w = v - 1; o.U = w; return w; }
      private static long UpL(Box o) { var v = o.L; var w = v + 1; o.L = w; return w; }
      private static ulong DownW(Box o) { var v = o.W; var w = v - 1; o.W = w; return v; }
      private static Box Made(int n) => new Box(n);
      public static double OfThis(int n) => new Box(n).Mine();
      public static double Doubles(int n) { var o = new Box(n); return DownD(o) * 100 + o.D; }
      public static double Floats(int n) { var o = new Box(n); return UpF(o) * 100 + o.F; }
      public static int Ints(int n) { var o = new Box(n); var s = UpI(o); s = s * 7 + NextI(o); s = s * 7 + DownI(o); return s * 7 + LessI(o); }
      public static int Top(int n) { var o = new Box(int.MaxValue); return UpI(o) - o.I + n; }
      public static int Bottom(int n) { var o = new Box(int.MinValue); return LessI(o) - n; }
      public static uint Uints(int n) { var o = new Box(n); return UpU(o) * 10 + DownU(o); }
      public static uint Around(int n) { var o = new Box(0); return DownU(o) + (uint)n; }
      public static long Longs(int n) { var o = new Box(n); o.L = long.MaxValue; return UpL(o) + n; }
      public static ulong Ulongs(int n) { var o = new Box(0); DownW(o); return o.W - (ulong)n; }
      public static int OfField(int n) { var o = new Box(n); o.Next = new Box(5); return UpI(o.Next) * 10 + o.Next.I; }
      public static int OfResult(int n) => NextI(Made(n));
      public static int Twice(int n) { var o = new Box(n); return UpI(o) * 100 + UpI(o) * 10 + o.I; }
      public static int Beside(int n) { var o = new Box(n); return o.I * 100 + NextI(o) * 10 + o.I; }
      public static int Index(int n) { var a = new int[] { 3, 1, 4, 1 }; var o = new Box(n); var x = a[UpI(o)]; return x * 10 + o.I; }
      public static int Missing(int n) { var o = new Box(n); o.Next = n > 3 ? null : new Box(1); return UpI(o.Next) + n; }
    }
    """;

  [Test, Category("Slow")]
  public void AFunctionThatStepsAField_IsTheOperatorWhereItIsCalled([Values] CppStandard standard) {
    var source = Check(Stepped, standard);
    Assert.Multiple(() => {
      foreach (var form in new[] { "->d++", "--o->d", "++o->f", "ply_post_inc(o->i)", "ply_pre_inc(o->i)", "ply_post_dec(o->i)", "ply_pre_dec(o->i)", "o->u++", "--o->u", "ply_pre_inc(o->l)", "o->w--" })
        Assert.That(source, Does.Contain(form));
      // The one that is public stays for its callers; nothing calls it any longer.
      Assert.That(Regex.Matches(source, @"^(?:static )?\S+ (?:up|down|next|less)_\w\(const", RegexOptions.Multiline).Select(match => match.Value), Is.EqualTo(new[] { "double up_d(const" }));
      Assert.That(Regex.Matches(source, @"\bup_d\("), Has.Count.EqualTo(1));
    });
  }

  /// <summary>Test design 4 to 6: one thing of each function is not that of a step, or its call has to stay.</summary>
  [TestCase("private static int Step(Box o) { var v = o.X; var w = v + 2; o.X = w; return v; }", TestName = "AnotherAmount")]
  [TestCase("private static int Step(Box o) { var v = o.X; var w = v * 1; o.X = w; return v; }", TestName = "AnotherOperator")]
  [TestCase("private static int Step(Box o) { var v = o.X; var w = checked(v + 1); o.X = w; return v; }", TestName = "ATrapOnOverflow")]
  [TestCase("private static int Step(Box o) { var v = o.X; var w = v + 1; o.Y = w; return v; }", TestName = "AnotherFieldStored")]
  [TestCase("private static int Step(Box o) { var v = o.X; var w = o.Y; w = v + 1; o.X = w; return v; }", TestName = "AnotherStatement")]
  [TestCase("private static int Step(Box o) { var v = o.X; var w = v + 1; o.X = v; return w; }", TestName = "TheOldValueStored")]
  [TestCase("private static int Step(Box o) { var v = o.X; var w = v + 1; o.X = w; return 7; }", TestName = "AnotherResult")]
  [TestCase("private static int Step(Box o) { var v = o.X; var w = v + 1; o.X = w; return _n; } private static int _n = 3;", TestName = "AGlobalReturned")]
  [TestCase("private static double Step(Box o) { var v = o.X; var w = v + 1; _b.X = w; return v; } private static readonly Box _b = new Box(1);", TestName = "AnotherObject")]
  public void AFunctionThatIsNoStep_IsCalled(string step) {
    var module = Legalize(ImportCSharp(Boxed(step, "public static int F(int n) { var o = new Box(n); var s = (int)Step(o); return s * 10 + o.X; }")), CppProfile.Cpp20);
    Assert.That(CppFieldSteps.Of(module), Is.Empty);
    Assert.That(Source(module, CppProfile.Cpp20), Does.Contain("step("));
  }

  private static string Boxed(string step, string use) => $$"""
    using System;
    public sealed class Box { public int X; public int Y; public Box(int n) { X = n; Y = n; } }
    public static class Program {
      {{step}}
      {{use}}
    }
    """;

  private const string Step = "private static int Step(Box o) { var v = o.X; var w = v + 1; o.X = w; return v; }";

  /// <summary>Test design 5: a function value names the function, and one nobody calls is what the module is about.</summary>
  [TestCase("public static int F(int n) { Func<Box, int> f = Step; var o = new Box(n); return f(o) + Step(o); }", true)]
  [TestCase("public static int F(int n) => n;", true)]
  [TestCase("public static int F(int n) { var o = new Box(n); return Step(o); }", false)]
  public void AFunctionSomethingElseNames_Stays(string use, bool stays) {
    var module = Legalize(ImportCSharp(Boxed(Step, use)), CppProfile.Cpp20);
    var steps = CppFieldSteps.Of(module);
    Assert.That(steps.Keys, Is.EqualTo(new[] { "Step" }));
    Assert.That(CppFieldSteps.Unnamed(module, steps), Has.Count.EqualTo(stays ? 0 : 1));
    Assert.That(Regex.IsMatch(Source(module, CppProfile.Cpp20), @"^static std::int32_t step\(", RegexOptions.Multiline), Is.EqualTo(stays));
  }

  /// <summary>Test design 6: g++ warns of <c>x = x++</c>, in a closure as well, though the order is the one of the source.</summary>
  [TestCase("public static int F(int n) { var o = new Box(n); o.X = Step(o) * 2; return o.X; }")]
  [TestCase("public static int F(int n) { var o = new Box(n); Action f = () => o.X = Step(o) * 2; f(); return o.X; }")]
  public void AFieldGivenAStepOfItself_KeepsTheCall(string use) {
    var module = Legalize(ImportCSharp(Boxed(Step, use)), CppProfile.Cpp20);
    Assert.That(CppFieldSteps.Of(module), Is.Empty);
    Assert.That(Eval(module, "F", 5), Is.EqualTo(10));
  }

}
