using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A slice that a join or a conversion reads is a view, and so is one whose source is given another value, or is like a
/// new list that is written, before the function ends. Every function gives the values of the interpreter; the address
/// sanitizer sees a view of elements that are gone.
/// </summary>
[TestFixture]
public sealed class CppShownSliceTests {

  private const string Makers = """
      private static int[] Of(int n) { var r = new int[n + 6]; for (var i = 0; i < r.Length; ++i) r[i] = n * 3 + i; return r; }
      private static List<int> Listed(int n) { var r = new List<int>(); for (var i = 0; i < n + 6; ++i) r.Add(n * 5 + i); return r; }
      private static List<int> Slice(List<int> l, int s, int e) { var n = l.Count; var r = new List<int>(); var i = s < 0 ? Math.Max(n + s, 0) : Math.Min(s, n); var j = e < 0 ? Math.Max(n + e, 0) : Math.Min(e, n); for (; i < j; ++i) r.Add(l[i]); return r; }
    """;

  private const string Joins = """
      private static int[] Join(ReadOnlySpan<int> a, ReadOnlySpan<int> b) { var r = new int[a.Length + b.Length]; a.CopyTo(r); b.CopyTo(r.AsSpan(a.Length)); return r; }
      private static int Sum(int[] a) { var s = a.Length; foreach (var x in a) s = s * 3 + x; return s; }
    """;

  /// <summary>Slices for a join or a conversion alone, and the bounds of a slice.</summary>
  private const string Shown = """
    using System;
    using System.Collections.Generic;
    public static class Shown {
    MAKERS
    JOINS
      private static long[] Wide(ReadOnlySpan<int> a) { var r = new long[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i]; return r; }
      private static int[] Turned(List<int> l, int n) => Join(Slice(l, n, int.MaxValue).ToArray(), Slice(l, 0, n).ToArray());
      public static int Rotated(int n) { var list = Listed(2); var turned = Turned(list, n); return Sum(turned) * 5 + list.Count; }
      public static int OfArrays(int n) { var a = Of(n); var both = Join(a.AsSpan(2, 3).ToArray(), a.AsSpan(0, 2).ToArray()); return Sum(both); }
      public static int IntoItself(int n) { var list = Listed(n); list = new List<int>(Join(Slice(list, 2, 4).ToArray(), Slice(list, 0, 2).ToArray())); return list[0] * 100 + list[3] + list.Count; }
      public static long Widened(int n) { var list = Listed(n); var wide = Wide(Slice(list, 1, 4).ToArray()); wide[0] += 5; return wide[0] * 100 + list[1] + wide.Length; }
      public static int ToArray(int n) { var list = Listed(n); var array = Slice(list, 1, 3).ToArray(); return array[0] * 10 + array[1] + array.Length; }
      public static int Beyond(int n) { var list = Listed(1); var beyond = Slice(list, 1, 4).ToArray(); return beyond[n]; }
    }
    """;

  /// <summary>Slices whose source is replaced, written or freed behind their last use, or beside which a new list is written.</summary>
  private const string Ended = """
    using System;
    using System.Collections.Generic;
    public sealed class Box {
      public List<int> Data; public int Count;
      public Box(int n) { Data = new List<int>(); for (var i = 0; i < n + 6; ++i) Data.Add(n + i); Count = 0; }
    }
    public static class Ended {
    MAKERS
      private static int Taken(Box o, int k) { var tag = Slice(o.Data, -k, int.MaxValue); var s = tag.Count; for (var i = 0; i < tag.Count; ++i) s = s * 3 + tag[i]; o.Data = new List<int>(); o.Count = s; return s; }
      public static int OfField(int n) { var o = new Box(n); var s = Taken(o, 3); return s * 7 + o.Data.Count + o.Count; }
      private static int Within(Box o, int k) { var early = Slice(o.Data, 0, k); o.Data = new List<int>(); o.Data.Add(k); return early[0] * 10 + o.Data.Count; }
      public static int OfFieldRead(int n) => Within(new Box(n), 3);
      public static int OfVariable(int n) { var a = Of(n); var last = a.AsSpan(1, 2).ToArray(); var s = last[0] * 10 + last[1]; a = Of(n + 1); return s * 100 + a[0]; }
      public static int EveryRound(int n) { var a = Of(n); var s = 0; for (var i = 0; i < 3; ++i) { var each = a.AsSpan(i, 2).ToArray(); s = s * 3 + each[0] + each[1]; a = Of(i + 1); } return s; }
      private static List<int> Coded(List<int> plain) { var coded = new List<int>(); for (var i = 0; i + 2 <= plain.Count; i += 2) { var block = Slice(plain, i, i + 2); for (var j = 0; j < block.Count; ++j) coded.Add(block[j] * 3); coded[0]++; } return coded; }
      public static int BesideNew(int n) { var coded = Coded(Listed(n)); return coded[0] * 100 + coded.Count + coded[coded.Count - 1]; }
      private static List<int> Mixed(List<int> plain, int n) { var mixed = new List<int> { n }; var most = Slice(plain, 1, 4); for (var i = 0; i < most.Count; ++i) mixed.Add(most[i]); for (var j = 1; j < most.Count; ++j) mixed.Add(most[j]); return mixed; }
      private static List<int> Whole(ReadOnlySpan<int> lent) { var whole = new List<int>(); for (var i = 0; i < lent.Length; ++i) whole.Add(lent[i]); return whole; }
      public static int OfSpan(int n) { var whole = Whole(Of(n)); return whole[1] * 100 + whole.Count; }
      public static int Appended(int n) { var mixed = Mixed(Listed(n), n); return mixed[1] * 100 + mixed[mixed.Count - 1] + mixed.Count; }
      private static int[] Tag(List<int> given) { var tag = new int[2]; for (var i = 0; i < given.Count; ++i) tag[i & 1] += given[i]; return tag; }
      private static int Checked(List<int> input) { var body = Slice(input, 0, 4); var seal = Slice(input, 4, 6); var made = Tag(body); return made[0] - seal[0] + (made[1] - seal[1]) * 7; }
      public static int BesideCalled(int n) => Checked(Listed(n));
    }
    """;

  /// <summary>The source is written, or gets another value, while something still reads the slice.</summary>
  private const string Written = """
    using System;
    using System.Collections.Generic;
    public sealed class Holder { public int[] Kept; public Holder(int n) { Kept = new int[n]; } }
    public static class Written {
    MAKERS
    JOINS
      private static int[] Changing(int[] a) { a[1] = 70; return Of(1); }
      private static int[] Renewed(Holder o, int n) { o.Kept = Of(n); return Of(2); }
      public static int OfPart(int n) { var a = Of(n); var both = Join(a.AsSpan(0, 3).ToArray(), Changing(a)); return Sum(both) + a[1]; }
      public static int OfField(int n) { var o = new Holder(7); o.Kept[1] = n; var both = Join(o.Kept.AsSpan(0, 3).ToArray(), Renewed(o, n)); return Sum(both) + o.Kept[0]; }
      private static int Same(List<int> plain, List<int> coded) { var first = Slice(plain, 0, 2); coded[0] = 90; return first[0] * 100 + plain[0]; }
      public static int OfOneList(int n) { var list = Listed(n); return Same(list, list); }
      private static int Chosen(List<int> plain, int n) { var into = new List<int>(plain); if (n > 2) into = plain; var second = Slice(plain, 0, 2); into[0] = 90; return second[0] * 100 + plain[0]; }
      public static int OfChoice(int n) { var list = Listed(n); return Chosen(list, n); }
      private static int Replaced(List<int> plain) { var other = new List<int>(plain); plain = other; var third = Slice(plain, 0, 2); other[0] = 90; return third[0] * 100 + plain[0]; }
      public static int OfNewOne(int n) => Replaced(Listed(n));
      private static int Closed(List<int> plain) { var name = plain; var kept = new List<int>(plain); Action f = () => kept = name; f(); var sixth = Slice(plain, 0, 2); kept[0] = 90; return sixth[0] * 100 + plain[0]; }
      public static int OfClosure(int n) => Closed(Listed(n));
      private static void Give(ref List<int> into, List<int> from) { into = from; }
      private static int Referred(List<int> plain) { var given = new List<int>(plain); Give(ref given, plain); var seventh = Slice(plain, 0, 2); given[0] = 90; return seventh[0] * 100 + plain[0]; }
      public static int OfReference(int n) => Referred(Listed(n));
      public static int InTheNextRound(int n) { var a = Of(n); var s = 0; for (var i = 0; i < 3; ++i) { var fourth = a.AsSpan(0, 2).ToArray(); a = Of(i + 2); s = s * 3 + fourth[1] + a[0]; } return s; }
      public static int Lent(int n) { var made = new List<int> { n, 2, 3 }; Action f = () => made[0] = 50; var fifth = Slice(made, 0, 2); f(); return fifth[0] * 100 + made[0]; }
    }
    """;

  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  private static string Checked(string text, CppStandard standard) => Check(text.Replace("MAKERS", Makers, StringComparison.Ordinal).Replace("JOINS", Joins, StringComparison.Ordinal), standard, Sanitizers);

  /// <summary>The variables that are views of a part, each once.</summary>
  private static string[] Views(string source) => [.. Regex.Matches(source, @"^\s+\S*[Ss]pan<const \S+> (\w+) = (?:ply_view|slice)", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Distinct()];

  [Test, Category("Slow")]
  public void ASliceAJoinOrAConversionReads_IsAView([Values] CppStandard standard) {
    var source = Checked(Shown, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Match(@"join[^ (]*\(slice_view\([^;]*n, 2147483647\), slice_view\([^;]*0, n\)\);"));
      Assert.That(Views(source), Is.EquivalentTo(new[] { "array", "beyond" }));
      Assert.That(source, Does.Not.Contain("std::vector<std::int32_t> slice("), "no list is made of a part");
    });
  }

  [Test, Category("Slow")]
  public void ASliceReadBeforeItsSourceEnds_IsAViewWithoutAnOwner([Values] CppStandard standard) {
    var source = Checked(Ended, standard);
    Assert.Multiple(() => {
      Assert.That(Views(source), Is.EquivalentTo(new[] { "tag", "last", "each", "block", "most", "body", "seal" }));
      Assert.That(source, Does.Contain("mixed.insert(mixed.end(), most.begin(), most.end());").And.Contain("mixed.push_back(ply_at(most, j))").Or.Contain("mixed.push_back(most[j])"));
      Assert.That(source, Does.Not.Contain("whole.insert("), "a view of a caller may show anything");
      Assert.That(source, Does.Not.Contain("tag_array").And.Not.Contain("last_array").And.Not.Contain("each_array"));
    });
  }

  /// <summary>The one view there is shows the copy that is made in front of what writes its source.</summary>
  [Test, Category("Slow")]
  public void ASliceWhoseSourceIsWrittenBeforeItIsRead_IsACopy([Values] CppStandard standard) {
    var source = Checked(Written, standard);
    Assert.Multiple(() => {
      Assert.That(Views(source), Is.EqualTo(new[] { "held_2" }));
      Assert.That(Regex.Matches(source, @"std::vector<std::int32_t> held_1 = ply_to_vector").Count, Is.EqualTo(2));
      Assert.That(source, Does.Not.Contain("slice_view("));
    });
  }

}
