using System;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The half a round keeps is moved behind the new one (#4674). Every function gives the values of the interpreter; the address
/// sanitizer and the assertions of libstdc++ see a half read behind its move.
/// </summary>
[TestFixture]
public sealed class CppKeptHalfTests {

  /// <summary>What makes the halves: their length is not known, so none is a <c>std::array</c>.</summary>
  private const string Makers = """
      private static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; }
      private static int Sum(int[] a) { var s = a.Length; foreach (var x in a) s = s * 3 + x; return s; }
      private static int[] Mix(int[] a, int[] b) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i] * 2 + b[i]; return r; }
    """;

  /// <summary>Test design 1 and 5: rounds that keep a half nothing writes.</summary>
  private const string Kept = """
    using System;
    using System.Collections.Generic;
    public static class Kept {
    MAKERS
      private static int[] Fails(int[] a, int n) { if (n > 2) throw new InvalidOperationException(); return Mix(a, a); }
      public static int Alone(int n) { var left = Of(n); var right = Mix(left, left); for (var i = 0; i < n; ++i) { var temp = (int[])right.Clone(); right = Mix(left, right); left = temp; } return Sum(left) - Sum(right) * 5; }
      public static int WithKey(int n) { var one = Of(n); var two = Mix(one, one); for (var i = 0; i < n; ++i) { var held = (int[])two.Clone(); var key = Of(n); key[0] += i; two = Mix(one, Mix(two, key)); one = held; } return Sum(one) - Sum(two) * 5; }
      public static int Unrolled(int n) { var l = Of(n); var r = Mix(l, l); var first = (int[])r.Clone(); r = Mix(l, r); l = first; var second = (int[])l.Clone(); l = Mix(r, l); r = second; return Sum(l) - Sum(r) * 5; }
      public static int Thrown(int n) { var up = Of(n); var down = Of(n + 1); try { var old = (int[])down.Clone(); down = Fails(down, n); up = old; } catch (InvalidOperationException) { up[0] += 7; } return Sum(up) - Sum(down) * 5; }
    }
    """;

  /// <summary>Test design 2 to 4: each round but for one thing.</summary>
  private const string Other = """
    using System;
    using System.Collections.Generic;
    public sealed class Half { public int[] Data; public Half(int n) { Data = new int[n]; } }
    public static class Other {
    MAKERS
      private static int[] Eat(int[] a) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) { r[i] = a[i] * 2; a[i] = 1; } return r; }
      public static int ReadBetween(int n) { var a = Of(n); var b = Of(n + 1); var t = (int[])b.Clone(); var s = t[0]; b = Mix(a, b); a = t; return Sum(a) + Sum(b) * s; }
      public static int ReadInside(int n) { var a = Of(n); var b = Of(n); var t = (int[])b.Clone(); b = Mix(a, t); a = t; return Sum(a) + Sum(b); }
      public static int ReadBehind(int n) { var a = Of(n); var b = Of(n + 1); var t = (int[])b.Clone(); b = Mix(a, b); a = t; return Sum(a) + Sum(b) + t.Length; }
      public static int Written(int n) { var a = Of(n); var b = Of(n + 1); var t = (int[])b.Clone(); b[0] = 9; b = Mix(a, b); a = t; return Sum(a) + Sum(b); }
      public static int Eaten(int n) { var a = Of(n); var b = Of(n + 1); var t = (int[])b.Clone(); b = Eat(b); a = t; return Sum(a) + Sum(b); }
      public static int GivenBefore(int n) { var a = Of(n); var b = Of(n + 1); var t = (int[])b.Clone(); if (n > 1) b = Of(n + 2); b = Mix(a, b); a = t; return Sum(a) + Sum(b); }
      public static int OfParameter(int n) => Round(Of(n), Of(n + 1));
      private static int Round(int[] a, int[] b) { var c = Of(1); var t = (int[])b.Clone(); b = Mix(a, b); c = t; return Sum(c) + Sum(b); }
      public static int Captured(int n) { var a = Of(n); var b = Of(n + 1); Func<int> f = () => b.Length; var t = (int[])b.Clone(); b = Mix(a, b); a = t; return Sum(a) + Sum(b) + f(); }
      public static int ToField(int n) { var o = new Half(1); var b = Of(n); var t = (int[])b.Clone(); b = Mix(b, b); o.Data = t; return Sum(o.Data) + Sum(b); }
      public static int ToItself(int n) { var b = Of(n); var t = (int[])b.Clone(); b = Mix(b, b); b = t; return Sum(b); }
      public static int InOneBranch(int n) { var a = Of(n); var b = Of(n + 1); var t = (int[])b.Clone(); if (n > 1) { b = Mix(a, b); } a = t; return Sum(a) + Sum(b); }
      public static int NotGiven(int n) { var a = Of(n); var b = Of(n); { var t = (int[])b.Clone(); b = Mix(a, b); } return Sum(a) + Sum(b); }
    }
    """;

  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  private static string Written(string text, CppStandard standard) => Check(text.Replace("MAKERS", Makers, StringComparison.Ordinal), standard, Sanitizers);

  [Test, Category("Slow")]
  public void AHalfNothingWrites_IsMovedBehindTheNewOne([Values] CppStandard standard) {
    var source = Written(Kept, standard);
    Assert.Multiple(() => {
      foreach (var (taker, half, temporary) in new[] { ("left", "right", "temp"), ("one", "two", "held"), ("l", "r", "first"), ("r", "l", "second"), ("up", "down", "old") })
        Assert.That(source, Does.Match($@"{temporary} = [^\n]*;\n +{taker} = (std::move\({half}\)|std::vector<std::int32_t>\({half}\.begin\(\), {half}\.end\(\)\));\n +{half} = std::move\({temporary}\);"));
      Assert.That(source, Does.Contain("left = std::move(right);"));
      Assert.That(source, Does.Contain("one = std::move(two);"));
    });
  }

  [Test, Category("Slow")]
  public void AHalfSomethingElseReadsOrWrites_StaysACopyInFront([Values] CppStandard standard) {
    var source = Written(Other, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Not.Contain("a = std::move(b);"));
      Assert.That(source, Does.Not.Contain("b = std::move(t);\n  return Sum"));
      Assert.That(source, Does.Not.Match(@"\b(a|c) = std::vector<std::int32_t>\(b\);"));
    });
  }

}
