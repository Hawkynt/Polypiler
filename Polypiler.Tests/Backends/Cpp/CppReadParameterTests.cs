using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A slice that is passed to functions that only read it is a view, and their parameters are views as well (#4664). Every
/// function gives the values of the interpreter; the address sanitizer sees a view of elements that are gone.
/// </summary>
[TestFixture]
public sealed class CppReadParameterTests {

  /// <summary>What makes the arrays and lists, and a slice as the frontends write it: a loop that appends between two clamped positions.</summary>
  private const string Makers = """
      private static int[] Of(int n) { var r = new int[n + 4]; for (var i = 0; i < r.Length; ++i) r[i] = n * 3 + i; return r; }
      private static List<int> Listed(int n) { var r = new List<int>(); for (var i = 0; i < n + 4; ++i) r.Add(n * 5 + i); return r; }
      internal static List<int> Slice(List<int> l, int s, int e) { var n = l.Count; var r = new List<int>(); var i = s < 0 ? Math.Max(n + s, 0) : Math.Min(s, n); var j = e < 0 ? Math.Max(n + e, 0) : Math.Min(e, n); for (; i < j; ++i) r.Add(l[i]); return r; }
    """;

  /// <summary>Test design 1 to 3 and 8: every way to a function that only reads, and what stands beside it.</summary>
  private const string Viewed = """
    using System;
    using System.Collections.Generic;
    public interface ITurn { int First(int[] block); }
    public sealed class Turner : ITurn { public int First(int[] block) => block[0]; }
    public class Cipher { public int Key; public List<int> Buffer; public Cipher(int n) { Key = n; Buffer = new List<int>(); } public virtual int Turn(int[] block) => block[0] + Key; public int Twice(int[] once) => Turn(once) * 2; public int All(int n) { var s = 0; for (var i = 0; i < n; i += 2) { var bytes = Viewed.Slice(Buffer, i, i + 2); s = s * 3 + Fold(bytes); } Buffer = new List<int>(); return s; } private int Fold(List<int> chunk) { var s = Key; for (var i = 0; i < chunk.Count; ++i) s = s * 5 + chunk[i]; return s; } }
    public sealed class Other : Cipher { public Other(int n) : base(n) { } public override int Turn(int[] block) { var s = block.Length; for (var i = 0; i < block.Length; ++i) s ^= block[i] * Key; return s; } }
    public static class Viewed {
    MAKERS
      private static int Sum(int[] a) { var s = a.Length; for (var i = 0; i < a.Length; ++i) s = s * 3 + a[i]; return s; }
      private static int Outer(int[] whole, int k) => k > 0 ? Sum(whole) : whole[0];
      private static int Down(int[] down, int k) => k <= 0 ? down[0] : Down(down, k - 1) + down[1];
      private static int Head(int[] head) { var two = head.AsSpan(0, 2).ToArray(); return Sum(two); }
      private static int[] Tail(int[] tail) => tail.AsSpan(1).ToArray();
      private static int Last(List<int> last) { var end = Slice(last, -1, int.MaxValue); return end[0]; }
      private static List<int> Rest(List<int> rest) => Slice(rest, 1, int.MaxValue);
      private static int Mixed(int[] from, int[] into) { into[0] = from[0] + 1; return into[0] * 10 + from.Length; }
      private static int Pushes(int[] items) { var r = new List<int>(); for (var i = 0; i < items.Length; ++i) r.Add(items[i] + 1); return r[0] * 10 + r.Count; }
      public static int ToOne(int n) { var a = Of(n); var v1 = a.AsSpan(1, 3).ToArray(); return Sum(v1); }
      public static int Through(int n) { var a = Of(n); var v2 = a.AsSpan(1, 3).ToArray(); return Outer(v2, n) * 10 + v2[0]; }
      public static int Recursive(int n) { var a = Of(n); var v3 = a.AsSpan(1, 3).ToArray(); return Down(v3, n); }
      public static int Sliced(int n) { var a = Of(n); var v4 = a.AsSpan(1, 3).ToArray(); return Head(v4) * 100 + Tail(v4)[1]; }
      public static int OfList(int n) { var l = Listed(n); var v5 = Slice(l, 1, 3); return Last(v5) * 100 + Rest(v5).Count; }
      public static int Alone(int n) { var a = Of(n); return Sum(a.AsSpan(1, 2).ToArray()) * 10 + a[0]; }
      public static int AloneOfList(int n) { var l = Listed(n); return Last(Slice(l, 0, 2)); }
      public static int OfClass(int n) { var c = new Cipher(n); if (n > 2) c = new Other(n); var a = Of(n); var v6 = a.AsSpan(1, 3).ToArray(); return c.Turn(v6) * 10 + c.Twice(v6); }
      public static int ByInterface(int n) { ITurn t = new Turner(); var a = Of(n); var v11 = a.AsSpan(0, 3).ToArray(); return t.First(v11); }
      private static int Both(List<int> both, int x) => both[0] * 100 + x;
      private static int Added(List<int> l) { l.Add(3); return l.Count; }
      public static int BesideCall(int n) { var l = Listed(n); var o = Listed(1); var v12 = Slice(l, 0, 2); return Both(v12, Added(o)) + Both(l, Added(o)); }
      public static int Blocks(int n) { var c = new Cipher(3); for (var i = 0; i < n; ++i) c.Buffer.Add(i * 7); return c.All(n); }
      public static int BesideWritten(int n) { var a = Of(n); var b = Of(1); var v7 = a.AsSpan(0, 2).ToArray(); return Mixed(v7, b) * 10 + b[0]; }
      public static int WrittenBehind(int n) { var a = Of(n); var v8 = a.AsSpan(0, 2).ToArray(); var s = Sum(v8); a[0] = 50; return s * 100 + a[0]; }
      public static int OwnList(int n) { var a = Of(n); var v9 = a.AsSpan(0, 2).ToArray(); return Pushes(v9); }
      public static int WholeToo(int n) { var a = Of(n); var o = new Other(2); return Sum(a) + Sum(Of(1)) + o.Turn(a) + Last(Listed(n)); }
      public static int Missing(int n) { var a = Of(n + 1); var v10 = a.AsSpan(0, 3).ToArray(); return Down(v10, 0) + At(v10, n); }
      private static int Filled(int[] filled) { filled.AsSpan(1, 2).Fill(4); return filled[1]; }
      private static int Zeroed(int[] zeroed, int n) { if (n > 1) return Zeroed(zeroed, n - 1); zeroed[0] = 0; return zeroed.Length; }
      private static int Handed(int[] handed, int[] other, int n) => Zeroed(other, n) + handed[0];
      public static int BesideFilled(int n) { var a = Of(n); var b = Of(1); var v13 = a.AsSpan(0, 3).ToArray(); var s = Filled(b); return Sum(v13) * 10 + s; }
      public static int BesideOthers(int n) { var a = Of(n); var b = Of(1); var v14 = a.AsSpan(0, 3).ToArray(); return Handed(v14, b, n) * 10 + b[0]; }
      public static int ListOfPart(int n) { var a = Of(n); return Last(new List<int>(a.AsSpan(1, 2).ToArray())) + a[0]; }
      private static int At(int[] at, int i) => at[i];
    }
    """;

  /// <summary>Test design 4 to 7: the function does more than read, or what it runs reaches the elements.</summary>
  private const string Copied = """
    using System;
    using System.Collections.Generic;
    public sealed class Keeper { public int[] Kept; public List<int> Items; public Keeper(int[] given) { Kept = given; Items = new List<int>(); } public void Keep(int[] a) { Kept = a; } public int Touch(int[] a) { Kept[0] = 77; return a[0]; } public int Grow(List<int> l) { Items.Add(5); return l[0]; } public int Regrow(List<int> l) { for (var i = 0; i < 40; ++i) Items.Add(i); return l[0] + l.Count; } public int Renew(List<int> l) { Items = new List<int>(); Items.Add(4); return l[0] + l.Count; } }
    public sealed class Clearing { public int Seen; public Clearing(int[] a) { Seen = a[1]; a[0] = 0; } }
    public class Root { public virtual int Turn(int[] block) => block[0]; public int Look(int[] a) => a[2]; }
    public sealed class Writer : Root { public override int Turn(int[] block) { block[0] = 9; return block[0]; } public int Above(int[] a) { var c25 = a.AsSpan(1, 2).ToArray(); return base.Turn(c25); } }
    public static class Copied {
    MAKERS
      private static int Set(int[] a) { a[0] = 40; return a[0]; }
      private static int Later(int[] a, int k) => k > 0 ? Set(a) : a[0];
      private static int[] Same(int[] a) => a;
      private static int Tested(int[]? a) => a == null ? -1 : a[0];
      private static int Bound(int[] a) { Func<int> f = () => a[0]; return f(); }
      private static int Anew(int[] a, int n) { if (n > 2) a = Of(1); return a[0]; }
      private static IEnumerable<int> Walk(int[] a) { yield return a[0]; yield return a[1]; }
      private static int First(int[] a) => a[0];
      private static int Hit(int[] a, int[] b) { b[0] = 66; return a[0]; }
      private static int Two(List<int> l, int x) => l[0] * 100 + l[l.Count - 1] + x;
      private static int Longer(List<int> l) { for (var i = 0; i < 40; ++i) l.Add(i); return l.Count; }
      public static int Written(int n) { var a = Of(n); var c1 = a.AsSpan(0, 3).ToArray(); return Set(c1) * 100 + a[0]; }
      public static int WrittenLater(int n) { var a = Of(n); var c2 = a.AsSpan(0, 3).ToArray(); return Later(c2, n) * 100 + a[0]; }
      public static int GivenBack(int n) { var a = Of(n); var c3 = a.AsSpan(0, 3).ToArray(); var s = Same(c3); a[0] = 8; return s[0]; }
      public static int Null(int n) { var a = Of(n); var c4 = a.AsSpan(0, 3).ToArray(); return Tested(c4) + Tested(n > 3 ? null : a); }
      public static int Closed(int n) { var a = Of(n); var c5 = a.AsSpan(0, 3).ToArray(); return Bound(c5); }
      public static int Replaced(int n) { var a = Of(n); var c6 = a.AsSpan(0, 3).ToArray(); return Anew(c6, n); }
      public static int Iterated(int n) { var a = Of(n); var c7 = a.AsSpan(0, 3).ToArray(); var s = 0; foreach (var x in Walk(c7)) { a[1] = 3; s = s * 7 + x; } return s; }
      public static int AsValue(int n) { var a = Of(n); Func<int[], int> f = First; var c8 = a.AsSpan(0, 3).ToArray(); return f(c8) + First(c8); }
      public static int Kept(int n) { var a = Of(n); var k = new Keeper(a); var c9 = a.AsSpan(0, 3).ToArray(); k.Keep(c9); a[0] = 7; return k.Kept[0]; }
      public static int ToConstructor(int n) { var a = Of(n); var c10 = a.AsSpan(0, 3).ToArray(); var k = new Keeper(c10); a[0] = 7; return k.Kept[0]; }
      public static int SourceByField(int n) { var k = new Keeper(Of(n)); var c11 = k.Kept.AsSpan(0, 3).ToArray(); return k.Touch(c11) * 100 + k.Kept[0]; }
      public static int SourceByOther(int n) { var a = Of(n); var c12 = a.AsSpan(0, 3).ToArray(); return Hit(c12, a) * 100 + a[0]; }
      public static int SourceGrown(int n) { var k = new Keeper(Of(n)); k.Items.Add(n); var c13 = Slice(k.Items, 0, 2); return k.Grow(c13) * 10 + k.Items.Count; }
      public static int SourceRenewed(int n) { var k = new Keeper(Of(n)); k.Items.Add(n); var c14 = Slice(k.Items, 0, 2); return k.Renew(c14) * 10 + k.Items.Count; }
      public static int WholeGrown(int n) { var k = new Keeper(Of(n)); k.Items.Add(n); return k.Grow(k.Items) * 10 + k.Items.Count; }
      public static int WholeGrownToo(int n) { var k = new Keeper(Of(n)); k.Items.Add(n); var l = Listed(n); var c24 = Slice(l, 0, 2); var s = k.Regrow(c24); return s * 10 + k.Regrow(k.Items); }
      public static int WholeRenewed(int n) { var k = new Keeper(Of(n)); k.Items.Add(n); return k.Renew(k.Items) * 10 + k.Items.Count; }
      public static int BesideGrowing(int n) { var l = Listed(n); var c15 = Slice(l, 0, 2); var s = Two(c15, 1); return s + Two(l, Longer(l)); }
      public static int ByOverride(int n) { var r = new Root(); if (n > 2) r = new Writer(); var a = Of(n); var c17 = a.AsSpan(0, 3).ToArray(); return r.Turn(c17) * 100 + a[0]; }
      private static int Hand(int[] a, int[] b, int n) { var s = Zero(b, n); return s + a[0]; }
      private static int Zero(int[] b, int n) => n > 1 ? Zero(b, n - 1) : Set(b);
      private static int Choose(int[] a, int[] b, int[] c, int n) { Set(n > 2 ? b : c); return a[0]; }
      private static int Fresh(int[] a, int[] b) { b = Of(2); b[0] = 5; return a[0] + b[0]; }
      public static int ThroughOthers(int n) { var a = Of(n); var c18 = a.AsSpan(0, 3).ToArray(); return Hand(c18, a, n) * 100 + a[0]; }
      public static int ByChoice(int n) { var a = Of(n); var b = Of(1); var c19 = a.AsSpan(0, 3).ToArray(); return Choose(c19, a, b, n) * 100 + a[0]; }
      public static int ByOwnChoice(int n) { var a = Of(n); var b = Of(1); var c20 = a.AsSpan(0, 3).ToArray(); var s = Set(n > 2 ? a : b); return First(c20) * 100 + s; }
      public static int ByResult(int n) { var a = Of(n); var c21 = a.AsSpan(0, 3).ToArray(); var s = Set(Same(a)); return First(c21) * 100 + s; }
      public static int ByConstructor(int n) { var a = Of(n); var c22 = a.AsSpan(0, 3).ToArray(); var w = new Clearing(a); return First(c22) * 100 + a[0] + w.Seen; }
      public static int ByFreshOne(int n) { var a = Of(n); var c23 = a.AsSpan(0, 3).ToArray(); return Fresh(c23, a) * 100 + a[0]; }
      public static int ByBase(int n) { var a = Of(n); return new Writer().Above(a) * 100 + a[1]; }
      private static int Lacking(int k, int[] lacking) => k > 5 ? -1 : lacking[0];
      public static int OfNull(int n) { var a = Of(n); var c26 = a.AsSpan(1, 2).ToArray(); return Lacking(n, c26) * 10 + Lacking(n, n > 5 ? null : a); }
      private static int Second(int[] a) => a[1];
      private static int Filled(int[] a) { a.AsSpan(1, 2).Fill(4); return a[1]; }
      private static int Start(int[] a) => a[0] + 1;
      private static readonly int Started = Start(new[] { 7, 8 });
      public static int ByFill(int n) { var a = Of(n); var c27 = a.AsSpan(0, 3).ToArray(); var s = Filled(a); return Second(c27) * 100 + s; }
      public static int AsBoundMethod(int n) { var a = Of(n); var r = new Root(); Func<int[], int> f = r.Look; var c28 = a.AsSpan(0, 3).ToArray(); return f(c28) + r.Look(c28); }
      public static int AtStart(int n) { var a = Of(n); var c29 = a.AsSpan(0, 3).ToArray(); return Start(c29) + Started; }
      public static int AloneWritten(int n) { var a = Of(n); return Set(a.AsSpan(0, 3).ToArray()) * 100 + a[0]; }
      public static int AloneBesideWrite(int n) { var a = Of(n); return Hit(a.AsSpan(0, 3).ToArray(), a) * 100 + a[0]; }
    }
    """;

  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  private static string Checked(string text, CppStandard standard) => Check(text.Replace("MAKERS", Makers, StringComparison.Ordinal), standard, Sanitizers);

  /// <summary>The parameters of the C++ of a source that are read-only views.</summary>
  private static string[] Parameters(string source) => [.. Regex.Matches(source, @"^\S.*\) (?:const )?\{$", RegexOptions.Multiline).SelectMany(function => Regex.Matches(function.Value, @"[Ss]pan<const \S+> (\w+)")).Select(match => match.Groups[1].Value).Distinct()];

  [Test, Category("Slow")]
  public void ASliceThatIsPassedToAReader_IsAView([Values] CppStandard standard) {
    var source = Checked(Viewed, standard);
    TestContext.Out.WriteLine(source);
    Assert.Multiple(() => {
      Assert.That(Regex.Matches(source, @"std::vector<\S+> (v\d+|bytes|two|end) = ").Select(match => match.Value), Is.Empty);
      Assert.That(Parameters(source), Is.SupersetOf(new[] { "a", "whole", "down", "head", "tail", "last", "rest", "from", "items", "block", "once", "chunk", "at", "both", "handed" }));
      Assert.That(source, Does.Contain("std::vector<std::int32_t>& into"));
    });
  }

  [Test, Category("Slow")]
  public void ASliceWhoseReaderDoesMore_IsACopy([Values] CppStandard standard) {
    var source = Checked(Copied, standard);
    TestContext.Out.WriteLine(source);
    Assert.Multiple(() => {
      Assert.That(Regex.Matches(source, @"[Ss]pan<const \S+> (c\d+) = ").Select(match => match.Groups[1].Value), Is.Empty);
      Assert.That(Parameters(source), Is.Empty);
    });
  }

}
