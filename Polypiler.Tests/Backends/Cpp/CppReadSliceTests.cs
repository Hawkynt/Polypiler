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
/// A slice that is only read is a view of what it was copied from (#4592). Every function gives the values of the
/// interpreter; the address sanitizer sees a view of elements that are gone, and a value that is written too early.
/// </summary>
[TestFixture]
public sealed class CppReadSliceTests {

  /// <summary>What makes the arrays and lists, and a slice as the frontends write it: a loop that appends between two clamped positions.</summary>
  private const string Makers = """
      private static int[] Of(int n) { var r = new int[n + 4]; for (var i = 0; i < r.Length; ++i) r[i] = n * 3 + i; return r; }
      private static List<int> Listed(int n) { var r = new List<int>(); for (var i = 0; i < n + 4; ++i) r.Add(n * 5 + i); return r; }
      private static List<int> Slice(List<int> l, int s, int e) { var n = l.Count; var r = new List<int>(); var i = s < 0 ? Math.Max(n + s, 0) : Math.Min(s, n); var j = e < 0 ? Math.Max(n + e, 0) : Math.Min(e, n); for (; i < j; ++i) r.Add(l[i]); return r; }
      private static int Sum(int[] a) { var s = a.Length; foreach (var x in a) s = s * 3 + x; return s; }
    """;

  /// <summary>Test design 1 to 3 and 7: every source and every read of a view, the bounds of a slice among them.</summary>
  private const string Viewed = """
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] Data; public List<int> Items; public int Count; public Box(int n) { Data = new int[n]; Items = new List<int>(); Count = 0; } }
    public static class Viewed {
      private static readonly int[] _kept = new int[4];
    MAKERS
      public static int OfVariable(int n) { var a = Of(n); a[0]++; var part = a.AsSpan(1, 3).ToArray(); return part[0] * 100 + part[2] * 10 + part.Length; }
      public static int OfField(int n) { var o = new Box(n + 5); o.Data[2] = n; var shown = o.Data.AsSpan(1, 3).ToArray(); o.Count = 4; return shown[1] * 10 + o.Count; }
      public static int OfGlobal(int n) { _kept[2] = n; var global = _kept.AsSpan(1, 2).ToArray(); return global[1] * 10 + global.Length; }
      private static int First(int[] given) { var lent = given.AsSpan(1).ToArray(); return lent[0]; }
      public static int OfParameter(int n) => First(Of(n));
      public static int OfList(int n) { var list = Listed(n); var middle = Slice(list, 1, 3); return middle[1] * 10 + middle.Count; }
      public static int FromTheEnd(int n) { var list = Listed(n); var tail = Slice(list, -2, int.MaxValue); return tail[0] * 10 + tail.Count; }
      public static int Clamped(int n) { var list = Listed(2); var some = Slice(list, n, 3); var s = some.Count; for (var i = 0; i < some.Count; ++i) s = s * 7 + some[i]; return s; }
      public static int CopiedAgain(int n) { var a = Of(n); var once = a.AsSpan(1, 3).ToArray(); var own = (int[])once.Clone(); own[0] = 9; return own[0] * 100 + once[0]; }
      public static int ToList(int n) { var a = Of(n); var early = a.AsSpan(1, 3).ToArray(); var list = new List<int>(early); list.Add(1); return list.Count * 100 + early[1]; }
      public static int PartOfPart(int n) { var a = Of(n); var outer = a.AsSpan(1, 3).ToArray(); var inner = outer.AsSpan(1, 2).ToArray(); return inner[0] * 10 + inner.Length; }
      public static int PartOfPartBehind(int n) { var a = Of(n); var whole2 = a.AsSpan(1, 3).ToArray(); var part2 = whole2.AsSpan(1, 2).ToArray(); a[2] = 66; return part2[0] * 100 + a[2]; }
      public static int InTheLoop(int n) { var a = Of(n); var s = 0; for (var i = 0; i + 2 <= a.Length; i += 2) { var each = a.AsSpan(i, 2).ToArray(); s = s * 3 + each[0] * each[1]; } return s; }
      public static int WrittenBehind(int n) { var a = Of(n); var before = a.AsSpan(0, 2).ToArray(); var s = before[0] + before[1]; a[0] = 50; return s * 100 + a[0]; }
      public static int BesideOther(int n) { var a = Of(n); var into = Of(1); var xored = a.AsSpan(0, 4).ToArray(); for (var i = 0; i < 4; ++i) into[i] ^= xored[i]; return Sum(into); }
      public static int BesideCall(int n) { var a = Of(n); var held = a.AsSpan(0, 2).ToArray(); var s = Sum(Of(2)); return s + held[1]; }
      private static int SliceView(int[] a) => a[0];
      public static int BesideObject(int n) { var a = Of(n); var beside = a.AsSpan(0, 2).ToArray(); var o = new Box(3); o.Data[1] = SliceView(a); return beside[1] * 10 + o.Data[1]; }
      public static int BesideBytes(int n) { var a = Of(n); var bytes = new byte[n + 4]; var whole = a.AsSpan(0, 2).ToArray(); bytes[0]++; bytes[1] = 7; return whole[0] * 100 + bytes[0] * 10 + bytes[1]; }
      public static int AsArray(int n) { var list = Listed(n); var listed = Slice(list, 1, 3); var array = listed.ToArray(); array[0] = 1; return listed[0] * 10 + array[0]; }
      public static uint AsNumber(int n) { var b = new byte[n + 9]; b[2] = 5; b[4] = (byte)n; var word = b.AsSpan(1, 6).ToArray(); return BitConverter.ToUInt32(word, 1); }
      public static int Missing(int n) { var a = Of(n + 1); var short3 = a.AsSpan(0, 3).ToArray(); return short3[n]; }
    }
    """;

  /// <summary>Test design 4 to 6: the elements change, their place gets others, or the slice is more than read.</summary>
  private const string Copied = """
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] Data; public int[] More; public List<int> Items; public Box(int n) { Data = new int[n]; More = Data; Items = new List<int>(); } }
    public static class Copied {
      private static readonly int[] _kept = new int[4];
    MAKERS
      private static void Clear(int[] a) { for (var i = 0; i < a.Length; ++i) a[i] = 0; }
      private static void Renew(int n) { _kept[1] = n; }
      private static void Bump(ref int x) => x += 3;
      private static int[] Same(int[] a, int n) => n > 100 ? Of(1) : a;
      private static int Aliased(int[] one, int[] two) { var seen = one.AsSpan(0, 2).ToArray(); two[0] = 77; return seen[0]; }
      public static int WrittenItself(int n) { var a = Of(n); var c1 = a.AsSpan(0, 3).ToArray(); c1[0] = 40; return a[0] * 100 + c1[0]; }
      public static int SourceWritten(int n) { var a = Of(n); var c2 = a.AsSpan(0, 3).ToArray(); a[0] = 40; return a[0] * 100 + c2[0]; }
      public static int SourceStepped(int n) { var a = Of(n); var c3 = a.AsSpan(0, 3).ToArray(); a[0]++; return a[0] * 100 + c3[0]; }
      public static int WrittenByCall(int n) { var a = Of(n); var c4 = a.AsSpan(0, 3).ToArray(); Clear(a); return a[0] * 100 + c4[0]; }
      public static int WrittenAsParameter(int n) { var a = Of(n); return Aliased(a, a); }
      public static int Grown(int n) { var list = Listed(n); var c5 = Slice(list, 0, 2); list.Add(8); return list.Count * 100 + c5[0]; }
      public static int GivenAnew(int n) { var a = Of(n); var c6 = a.AsSpan(0, 3).ToArray(); a = Of(1); return a[0] * 100 + c6[0]; }
      public static int FieldGivenAnew(int n) { var o = new Box(n + 5); o.Data[1] = 6; var c7 = o.Data.AsSpan(0, 3).ToArray(); o.Data = Of(1); return o.Data[0] * 100 + c7[1]; }
      public static int GlobalWritten(int n) { Renew(n); var c8 = _kept.AsSpan(0, 2).ToArray(); Renew(n + 4); return _kept[1] * 100 + c8[1]; }
      public static int PassedOn(int n) { var a = Of(n); var c9 = a.AsSpan(0, 3).ToArray(); return Sum(c9); }
      public static int Kept(int n) { var a = Of(n); var o = new Box(1); var c10 = a.AsSpan(0, 3).ToArray(); o.Data = c10; a[0] = 7; return o.Data[0]; }
      public static int SecondValue(int n) { var a = Of(n); var c11 = a.AsSpan(0, 3).ToArray(); if (n > 2) c11 = Of(5); return c11[0]; }
      public static int ByClosure(int n) { var a = Of(n); var c12 = a.AsSpan(0, 3).ToArray(); Func<int> f = () => c12[1]; a[1] = 9; return f(); }
      public static int BySpan(int n) { var a = Of(n); Span<int> all = a; var c13 = a.AsSpan(0, 3).ToArray(); all[0] = 5; return c13[0] * 10 + a[0]; }
      public static int ByFunction(int n) { var a = Of(n); Action f = () => a[0] = 3; var c14 = a.AsSpan(0, 3).ToArray(); f(); return c14[0] * 10 + a[0]; }
      public static int ByReference(int n) { var a = Of(n); var c15 = a.AsSpan(0, 3).ToArray(); Bump(ref a[0]); return c15[0] * 10 + a[0]; }
      public static int ByFill(int n) { var a = Of(n); var c16 = a.AsSpan(0, 3).ToArray(); Array.Fill(a, 4); return c16[0] * 10 + a[0]; }
      public static int ByCopy(int n) { var a = Of(n); var c17 = a.AsSpan(0, 3).ToArray(); Array.Copy(Of(8), a, 3); return c17[0] * 10 + a[0]; }
      public static int ByViewCopy(int n) { var a = Of(n); var c22 = a.AsSpan(0, 3).ToArray(); Of(8).AsSpan(0, 2).CopyTo(a.AsSpan(1)); return c22[1] * 10 + a[1]; }
      public static int ByViewFill(int n) { var a = Of(n); var c23 = a.AsSpan(0, 3).ToArray(); a.AsSpan(0, 2).Fill(8); return c23[1] * 10 + a[1]; }
      public static int ListStepped(int n) { var list = Listed(n); var c24 = Slice(list, 0, 2); list[0]++; return list[0] * 100 + c24[0]; }
      private static int Again(int[] given, int n) { given[0] += 5; if (n <= 0) return given[0]; var next = Of(n); var c25 = next.AsSpan(0, 3).ToArray(); var s = Again(next, n - 1); return s * 3 + c25[0]; }
      public static int ByFieldOfOneArray(int n) { var o = new Box(n + 5); o.More = o.Data; o.Data[1] = n; var c27 = o.Data.AsSpan(1, 3).ToArray(); o.More[1] = 4; o.More[2]++; return c27[0] * 10 + o.More[1]; }
      public static int ByLaterSpan(int n) { var a = Of(n); var c30 = a.AsSpan(0, 3).ToArray(); ReadOnlySpan<int> later = c30; a[0] = 70; return later[0] * 10 + a[0]; }
      private static ReadOnlySpan<int> Tail(ReadOnlySpan<int> all) => all.Slice(1);
      public static int ByReturnedSpan(int n) { var a = Of(n); var c31 = a.AsSpan(0, 3).ToArray(); var rest = Tail(c31); a[1] = 70; return rest[0] * 10 + a[1]; }
      private static int Through(ref int given, int[] a) { var c28 = a.AsSpan(0, 3).ToArray(); given = 50; return c28[0] * 10 + a[0]; }
      private static int Stepped(ref int given, int[] a) { var c29 = a.AsSpan(0, 3).ToArray(); given++; return c29[0] * 10 + a[0]; }
      public static int ByGivenReference(int n) { var a = Of(n); return Through(ref a[0], a); }
      public static int ByGivenStep(int n) { var a = Of(n); return Stepped(ref a[0], a); }
      private static IEnumerable<int> Walk(int n) { var a = Of(n); var c26 = a.AsSpan(0, 3).ToArray(); yield return c26[0]; yield return c26[1]; }
      public static int InIterator(int n) { var s = 0; foreach (var x in Walk(n)) s = s * 7 + x; return s; }
      public static int ByItself(int n) => Again(Of(1), Math.Min(n, 4));
      public static int InNextRound(int n) { var a = Of(n); var s = 0; for (var i = 0; i < 3; ++i) { var c18 = a.AsSpan(0, 3).ToArray(); for (var j = 0; j < 3; ++j) { s = s * 3 + c18[j]; a[2 - j] += j; } } return s; }
      public static int OfSecondName(int n) { var a = Of(n); var b = Same(a, n); var c19 = a.AsSpan(0, 3).ToArray(); b[0] = 60; return c19[0] * 10 + a[0]; }
      public static int OfResult(int n) { var c20 = Of(n).AsSpan(0, 3).ToArray(); return c20[0]; }
      public static int ElementByReference(int n) { var a = Of(n); var c21 = a.AsSpan(0, 3).ToArray(); Bump(ref c21[0]); return a[0] * 10 + c21[0]; }
    }
    """;

  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  /// <summary>The variables of the C++ of a source that are views of a part, each once.</summary>
  private static string[] Views(string text, CppStandard standard, out string source) {
    source = Check(text.Replace("MAKERS", Makers, StringComparison.Ordinal), standard, Sanitizers);
    return [.. Regex.Matches(source, @"^\s+\S*[Ss]pan<const \S+> (\w+) = (?:ply_view|slice)", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Distinct()];
  }

  [Test, Category("Slow")]
  public void ASliceThatIsOnlyRead_IsAView([Values] CppStandard standard) {
    var views = Views(Viewed, standard, out var source);
    Assert.Multiple(() => {
      Assert.That(views, Is.EquivalentTo(new[] { "part", "shown", "global", "lent", "middle", "tail", "some", "once", "early", "outer", "inner", "whole2", "each", "before", "xored", "held", "beside", "whole", "listed", "word", "short3" }));
      // Nothing makes a list of a part any longer.
      Assert.That(source, Does.Not.Contain("std::vector<std::int32_t> slice("));
      Assert.That(source, Does.Contain(" slice_views("));
    });
  }

  /// <summary>The views there are: <c>c9</c> is passed to a function that only reads it (<see cref="CppReadParameterTests"/>), <c>later</c> is a span of the source itself.</summary>
  [Test, Category("Slow")]
  public void ASliceWhoseElementsMayChange_IsACopy([Values] CppStandard standard)
    => Assert.That(Views(Copied, standard, out _), Is.EqualTo(new[] { "c9", "later" }));

  /// <summary>What stands between a slice and its last use.</summary>
  public enum Between {
    Nothing,
    Foreign,
    CallOfForeign,
    ElementStep,
    OtherStep
  }

  /// <summary>Test design 4: code the module does not have may write any array; an element is stepped where it is.</summary>
  [Test]
  public void ASliceWithSomethingBehindIt_IsAViewWhereThatWritesNothingOfIt([Values] Between between) {
    var array = IrType.Array(IrType.I32);
    var (number, all, part, other) = (L("n", IrType.I32), L("all", array), L("part", array), L("other", array));
    var foreign = new IrForeignFunction("ply_test_touch", false, "native", IrType.I32, [new("x", IrType.I32, IrMarshal.Blittable)]);
    IrExpr made = new IrNewArray(array, R(number)), call = new IrForeignCall(foreign.Name, IrType.I32, [R(number)]);
    IrExpr? behind = between switch {
      Between.Foreign => call,
      Between.CallOfForeign => new IrCall("touch", IrType.I32, [R(number)]),
      Between.ElementStep => new IrStep(new IrArrayLoad(R(all), I(1)), true, true, false),
      Between.OtherStep => new IrStep(new IrArrayLoad(R(other), I(1)), true, true, false),
      _ => null
    };
    var module = new IrModule("test", [
      Function("f", true, IrType.I32, [number], [
        new IrDeclare(all, made),
        new IrDeclare(other, new IrNewArray(array, R(number))),
        new IrDeclare(part, new IrIntrinsic(IrIntrinsicOp.ViewToArray, array, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.I32), [R(all), I(1), I(2)])])),
        .. behind is null ? new IrStmt[0] : [new IrExprStmt(behind)],
        new IrReturn(new IrBinary(IrBinaryOp.Add, new IrArrayLoad(R(part), I(0)), new IrArrayLength(R(other))))
      ]),
      Function("touch", false, IrType.I32, [number], [new IrReturn(call)])
    ]) { ForeignFunctions = [foreign] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Source(module, CppProfile.Cpp20), Does.Contain(between is Between.Nothing or Between.OtherStep ? "std::span<const std::int32_t> part = ply_view_of" : "std::vector<std::int32_t> part = "));
  }

}
