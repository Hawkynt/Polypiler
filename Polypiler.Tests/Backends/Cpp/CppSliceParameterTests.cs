using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A slice that is passed to a function that only reads it is a view, as the parameter is (#4664). Every function gives the
/// values of the interpreter; the address sanitizer sees a view of elements that are gone.
/// </summary>
[TestFixture]
public sealed class CppSliceParameterTests {

  private const string Arrays = """
      private static int[] Of(int n) { var r = new int[n + 6]; for (var i = 0; i < r.Length; ++i) r[i] = n * 3 + i; return r; }
    """;

  private const string Makers = Arrays + "\n" + """
      private static List<int> Listed(int n) { var r = new List<int>(); for (var i = 0; i < n + 6; ++i) r.Add(n * 5 + i); return r; }
      private static List<int> Slice(List<int> l, int s, int e) { var n = l.Count; var r = new List<int>(); var i = s < 0 ? Math.Max(n + s, 0) : Math.Min(s, n); var j = e < 0 ? Math.Max(n + e, 0) : Math.Min(e, n); for (; i < j; ++i) r.Add(l[i]); return r; }
    """;

  /// <summary>Test design 1 to 3 and 7: the parameters are views; each has a name of its own.</summary>
  private const string Viewed = """
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] Data; public Box(int n) { Data = new int[n]; } }
    public static class Viewed {
      private static readonly int[] _kept = new int[6];
    MAKERS
      private static int Two(int[] two) => two[0] * 10 + two[1];
      public static int OfVariable(int n) { var a = Of(n); return Two(a.AsSpan(1, 2).ToArray()); }
      public static int OfField(int n) { var o = new Box(n + 6); o.Data[2] = n; return Two(o.Data.AsSpan(1, 2).ToArray()); }
      public static int OfGlobal(int n) { _kept[2] = n; return Two(_kept.AsSpan(2, 2).ToArray()); }
      public static int Whole(int n) { var a = Of(n); return Two(a); }
      public static int OfResult(int n) => Two(Of(n));
      public static int Written(int n) => Two(new[] { n, 4 });
      public static int Chosen(int n) { var a = Of(n); return Two(n > 2 ? a.AsSpan(3, 2).ToArray() : a); }
      public static int ByVariable(int n) { var a = Of(n); var part = a.AsSpan(2, 3).ToArray(); return Two(part) + part[2]; }
      private static int Ended(List<int> ended) { var s = ended.Count; for (var i = 0; i < ended.Count; ++i) s = s * 7 + ended[i]; return s; }
      public static int OfList(int n) { var list = Listed(n); return Ended(Slice(list, 1, 4)); }
      public static int FromTheEnd(int n) { var list = Listed(n); return Ended(Slice(list, -2, int.MaxValue)); }
      public static int Clamped(int n) { var list = Listed(1); return Ended(Slice(list, n + 3, 8)); }
      public static int WholeList(int n) { var list = Listed(n); return Ended(list) * 3 + list.Count; }
      private static int Inner(int[] inner) => inner[1];
      private static int Outer(int[] outer) => Inner(outer) * 10 + outer.Length;
      public static int PassedAgain(int n) { var a = Of(n); return Outer(a.AsSpan(1, 3).ToArray()); }
      private static int Halves(List<int> halves) { var low = Slice(halves, 0, 2); var high = Slice(halves, 2, 4); return Ended(low) * 5 + Ended(high); }
      public static int Divided(int n) { var list = Listed(n); return Halves(Slice(list, 1, 5)); }
      private static int Changed(List<int> changed) { var own = Slice(changed, 0, 2); own[0] = 90; own.Add(3); return own[0] + own.Count + changed[0]; }
      public static int CopiedInside(int n) { var list = Listed(n); return Changed(Slice(list, 1, 3)); }
      private static int[] Doubled(int[] doubled) { var r = new int[doubled.Length]; for (var i = 0; i < r.Length; ++i) r[i] = doubled[i] * 2; return r; }
      public static int GivenBack(int n) { var a = Of(n); a = Doubled(a.AsSpan(1, 3).ToArray()); return a[0] * 10 + a.Length; }
      public static int IntoItself(int n) { var a = Of(n); a[1] = Two(a.AsSpan(1, 2).ToArray()); return a[1]; }
      private static int Down(int[] down, int n) => n <= 0 ? down[0] : Down(down, n - 1) + down[1];
      public static int Recursive(int n) { var a = Of(n); return Down(a.AsSpan(2, 2).ToArray(), n); }
      private static int Beyond(int[] beyond, int at) => beyond[at];
      public static int Missing(int n) { var a = Of(n + 1); return Beyond(a.AsSpan(0, 3).ToArray(), n); }
    }
    """;

  /// <summary>Test design 4 to 6: the elements change during the call, or the parameter is more than read.</summary>
  private const string Copied = """
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] Data; public List<int> Items; public Box(int n) { Data = new int[n]; Items = new List<int>(); } }
    public static class Copied {
      private static readonly int[] _kept = new int[6];
    MAKERS
      private static int Stores(int[] stored) { stored[0] = 5; return stored[0] + stored[1]; }
      public static int IsWritten(int n) { var a = Of(n); return Stores(a.AsSpan(1, 2).ToArray()) * 100 + a[1]; }
      private static int Keeps(Box o, int[] keeps) { o.Data = keeps; return keeps[0]; }
      public static int IsKept(int n) { var a = Of(n); var o = new Box(1); var s = Keeps(o, a.AsSpan(1, 2).ToArray()); a[1] = 70; return s * 100 + o.Data[0]; }
      private static int[] Same(int[] same) => same;
      public static int IsReturned(int n) { var a = Of(n); var b = Same(a.AsSpan(1, 2).ToArray()); a[1] = 70; return b[0]; }
      private static int Captured(int[] captured) { Func<int> f = () => captured[1]; return f(); }
      public static int IsCaptured(int n) { var a = Of(n); return Captured(a.AsSpan(1, 2).ToArray()); }
      private static int Absent(int[] absent) => absent == null ? 1 : absent[0];
      public static int IsAbsent(int n) { var a = Of(n); return Absent(n > 2 ? null : a.AsSpan(1, 2).ToArray()); }
      private static int Replaced(int[] replaced, int n) { if (n > 2) replaced = Of(1); return replaced[0]; }
      public static int IsReplaced(int n) { var a = Of(n); return Replaced(a.AsSpan(1, 2).ToArray(), n); }
      private static IEnumerable<int> Walk(int[] walked) { yield return walked[0]; yield return walked[1]; }
      public static int IsWalked(int n) { var a = Of(n); var w = Walk(a.AsSpan(1, 2).ToArray()); a[1] = 70; var s = 0; foreach (var x in w) s = s * 7 + x; return s; }
      private static int Both(int[] read, int[] into) { into[1] = 77; return read[0]; }
      public static int IsOther(int n) { var a = Of(n); return Both(a.AsSpan(1, 2).ToArray(), a) * 100 + a[1]; }
      private static int Renews(int[] renewed) { _kept[1] = 60; return renewed[0]; }
      public static int IsGlobal(int n) { _kept[1] = n; return Renews(_kept.AsSpan(1, 2).ToArray()) * 100 + _kept[1]; }
      private static int Function(int[] function) => function[0];
      public static int IsFunction(int n) { var a = Of(n); Func<int[], int> f = Function; return f(a) + Function(a.AsSpan(1, 2).ToArray()); }
      public static int Open(int[] open) => open[0];
      public static int IsPublic(int n) { var a = Of(n); return Open(a.AsSpan(1, 2).ToArray()); }
      private static int Swapped(Box o, int[] swapped) { o.Data = new int[9]; return swapped[1]; }
      public static int IsSwapped(int n) { var o = new Box(6); o.Data[1] = n; var a = Of(2); return Swapped(o, a.AsSpan(1, 2).ToArray()) * 100 + Swapped(new Box(1), a) + Swapped(o, o.Data); }
      private static int Branch(int[] branch) => branch[0] + branch.Length;
      public static int IsBranched(int n) { var a = Of(n); return Branch(n > 2 ? Of(n + 1) : a) * 10 + Branch(a.AsSpan(1, 2).ToArray()); }
      private static int[] Joined(int[] a, int[] b) { var r = new int[a.Length + b.Length]; for (var i = 0; i < r.Length; ++i) r[i] = i < a.Length ? a[i] : b[i - a.Length]; return r; }
      private static int _runs;
      private static int[] Counted(int n) { _runs = _runs * 3 + n; return Of(n); }
      public static int IsJoined(int n) { _runs = 0; var a = Of(n); return Branch(n > 2 ? Joined(Counted(n), Counted(n + 1)) : a) * 100 + Branch(a.AsSpan(1, 2).ToArray()) + _runs % 7; }
      private static int Grows(List<int> grown, List<int> list) { list.Add(1); list.Add(2); return grown[0] + grown.Count; }
      public static int IsGrown(int n) { var list = Listed(n); return Grows(Slice(list, 1, 3), list) * 10 + Grows(list, list); }
    }
    """;

  /// <summary>Test design 4: the call in an argument behind the slice, and what a loop writes between two calls.</summary>
  private const string Around = """
    using System;
    using System.Collections.Generic;
    public static class Around {
    ARRAYS
      private static int Bump(int[] a) { a[1] += 5; return a[1]; }
      private static int With(int[] with, int x) => with[0] * 100 + x;
      public static int BehindIt(int n) { var a = Of(n); return With(a.AsSpan(1, 2).ToArray(), Bump(a)) + With(a.AsSpan(3, 2).ToArray(), 1); }
      public static int BetweenThem(int n) { var a = Of(n); var s = 0; for (var i = 0; i + 2 <= a.Length; ++i) { s = s * 3 + With(a.AsSpan(i, 2).ToArray(), i); a[i + 1] += s & 7; } return s; }
      public static int BetweenSliceAndCall(int n) { var a = Of(n); var early = a.AsSpan(1, 2).ToArray(); a[1] = 60; return With(early, a[1]); }
    }
    """;

  /// <summary>What stands beside a view in a call keeps its form: a variable the statement assigns, and an array that may be <c>null</c>. A constructor with an overload for an array is given a view that is written down.</summary>
  private const string Beside = """
    using System;
    public sealed class Bad : Exception { public int Kind; public Bad(int[] all) { Kind = all.Length; } public Bad(ReadOnlySpan<int> some) { Kind = 100 + some.Length; } }
    public static class Beside {
    ARRAYS
      private static int[] Xor(int[] left, int[] right) { var r = new int[left.Length]; for (var i = 0; i < r.Length; ++i) r[i] = left[i] ^ right[i]; return r; }
      private static int[] Round(int[] data, int k) { var r = new int[data.Length]; for (var i = 0; i < r.Length; ++i) r[i] = data[i] * 3 + k; return r; }
      public static int Assigned(int n) { var a = Of(n + 4); var l = Round(a, 1); for (var i = 0; i < 3; ++i) l = Xor(l, Round(l, i)); l = Xor(l, a.AsSpan(1, 6).ToArray().Length > 9 ? a : l); l = Xor(a.AsSpan(0, 4).ToArray(), l); return l[0] * 100 + l[3]; }
      private static int Pair(int[] first, int[] second) { var s = first.Length + second.Length; for (var i = 0; i < first.Length; ++i) s = s * 3 + first[i] - second[i]; return s; }
      public static int Paired(int n) { var a = Of(n); var b = Of(n + 6); return Pair(a, b.AsSpan(2, a.Length).ToArray()); }
      private static int Handed(int[] whole, int[] handed) => Pair(whole, handed);
      public static int MayBeNull(int n) { var a = Of(n); return Handed(a, n > 5 ? null : a); }
      public static int OfTwoConstructors(int n) { var a = Of(n); try { throw new Bad((ReadOnlySpan<int>)a); } catch (Bad b) { return b.Kind; } }
      private static int Last(int[] shown, int[] missing) => shown.Length + missing.Length;
      public static int MayBeNullToo(int n) { var a = Of(n); var b = Of(n + 1); return Last(a.AsSpan(1, 2).ToArray(), a) * 100 + Last(a, n > 5 ? null : b); }
    }
    """;

  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  private static string Checked(string text, CppStandard standard) => Check(text.Replace("MAKERS", Makers, StringComparison.Ordinal).Replace("ARRAYS", Arrays, StringComparison.Ordinal), standard, Sanitizers);

  /// <summary>The parameters of the functions a C++ source defines that are views, the ones of the functions that make views aside.</summary>
  private static string[] Views(string source) => [.. Regex.Matches(source, @"^\S.*\{$", RegexOptions.Multiline).Where(line => !line.Value.Contains("slice_view", StringComparison.Ordinal) && !line.Value.Contains("ply_", StringComparison.Ordinal))
    .SelectMany(line => Regex.Matches(line.Value, @"[Ss]pan<const \S+> (\w+)")).Select(match => match.Groups[1].Value).Distinct()];

  [Test, Category("Slow")]
  public void AParameterThatIsOnlyRead_IsAViewWhereACallGivesItASlice([Values] CppStandard standard) {
    var source = Checked(Viewed, standard);
    Assert.Multiple(() => {
      Assert.That(Views(source), Is.EquivalentTo(new[] { "two", "ended", "inner", "outer", "halves", "changed", "doubled", "down", "beyond" }));
      // The one slice that is written is a copy of a view, and the one a condition chooses is a new array.
      Assert.That(Regex.Matches(source, @"ply_to_vector<std::int32_t>\(").Count, Is.EqualTo(2));
    });
  }

  [Test, Category("Slow")]
  public void AParameterThatIsMoreThanRead_IsNone([Values] CppStandard standard) {
    var source = Checked(Copied, standard);
    Assert.Multiple(() => {
      // What a field no longer holds and what a condition chooses is kept in a variable until the call ends.
      Assert.That(Views(source), Is.EquivalentTo(new[] { "swapped", "branch" }));
      Assert.That(Regex.Matches(source, @"lent_array = [^;{]").Count, Is.AtLeast(3));
      Assert.That(source, Does.Not.Contain("slice_view("));
    });
  }

  [Test, Category("Slow")]
  public void ASliceWrittenBeforeTheCallEnds_IsACopy([Values] CppStandard standard) {
    var source = Checked(Around, standard);
    Assert.Multiple(() => {
      Assert.That(Views(source), Is.EqualTo(new[] { "with" }));
      Assert.That(source, Does.Contain("std::vector<std::int32_t> early = "));
      Assert.That(Regex.Matches(source, @"ply_to_vector<std::int32_t>\(").Count, Is.EqualTo(2));
    });
  }

  [Test, Category("Slow")]
  public void WhatStandsBesideAView_IsNoSharedPointer([Values] CppStandard standard) {
    var source = Checked(Beside, standard);
    Assert.Multiple(() => {
      Assert.That(Views(source), Is.EquivalentTo(new[] { "left", "second", "shown", "some" }));
      Assert.That(source, Does.Contain("const std::vector<std::int32_t>& handed"));
      Assert.That(source, Does.Contain("const std::vector<std::int32_t>& missing"));
      Assert.That(source, Does.Not.Contain("held_"));
      Assert.That(source, Does.Contain("Bad(ply_view_of<"));
    });
  }

}
