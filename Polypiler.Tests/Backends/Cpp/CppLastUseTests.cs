using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A container a variable gives away for the last time is moved (#4588), and a copy of it is that move. Every function gives
/// the values of the interpreter; the address sanitizer and the assertions of libstdc++ see a container read behind its move.
/// </summary>
[TestFixture]
public sealed class CppLastUseTests {

  /// <summary>What makes the arrays: their length is not known, so none is a <c>std::array</c>.</summary>
  private const string Makers = """
      private static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; }
      private static int Sum(int[] a) { var s = a.Length; foreach (var x in a) s = s * 3 + x; return s; }
    """;

  /// <summary>Test design 1: every place a container is given to, by itself and as a copy.</summary>
  private const string Given = """
    using System.Collections.Generic;
    public sealed class Box { public int[] Data; public Box(int n) { Data = new int[n]; } }
    public static class Given {
    MAKERS
      private static int[] Mix(int[] a, int[] b) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i] * 2 + b[i]; return r; }
      private static int[] Copy(int n) { var made = Of(n); made[0] += 3; return (int[])made.Clone(); }
      private static int[] Whole(int n) { var given = Of(n); given[0] += 3; return given; }
      public static int ToVariable(int n) { var left = Of(n); var right = Mix(left, left); for (var i = 0; i < n; ++i) { var next = Mix(left, right); left = right; right = next; } return Sum(left) - Sum(right); }
      public static int ToNewVariable(int n) { var first = Of(n); var s = Sum(first); var second = first; return s + Sum(second); }
      public static int ToField(int n) { var o = new Box(1); var data = Of(n); o.Data = data; return o.Data[0] * 10 + o.Data.Length; }
      public static int ToElement(int n) { var rows = new[] { Of(1), Of(2) }; var row = Mix(Of(n), Of(n)); rows[1] = row; return rows[0][1] * 1000 + rows[1][0] * 10 + rows[1].Length; }
      public static int ToList(int n) { var rows = new List<int[]>(); for (var i = 0; i <= n; ++i) { var item = Of(i); rows.Add(item); } var s = 0; foreach (var row in rows) s += Sum(row); return s; }
      public static int CopiedToVariable(int n) { var source = Of(n); var taken = (int[])source.Clone(); taken[0]++; return Sum(taken); }
      public static int CopiedToList(int n) { var numbers = Of(n); var list = new List<int>(numbers); list.Add(4); return list.Count * 10 + list[0]; }
      public static int CopiedToResult(int n) => Sum(Copy(n)) + Sum(Whole(n));
    }
    """;

  /// <summary>Test design 2 to 4: the variable is read again, by a statement that may run later.</summary>
  private const string Again = """
    using System;
    using System.Collections.Generic;
    public static class Again {
    MAKERS
      private static int Third(int[] a, int n) { if (n > 5) throw new InvalidOperationException(); return a[n % 2]; }
      public static int SameStatement(int n) { var same = Of(n); var rows = new List<int[]>(); rows.Add(Of(3)); rows[0] = same; var twice = Of(n); rows[twice.Length - n - 1] = twice; return rows[0][0] * 10 + rows[0].Length; }
      public static int RightBehind(int n) { var read = Of(n); var other = read; return Sum(other) + read[0]; }
      public static int BehindTheBlock(int n) { var outer = Of(n); var other = Of(1); if (n > 2) { other = outer; } return Sum(other) + outer.Length; }
      public static int BeforeTheLoop(int n) { var before = Of(n); var last = Of(0); for (var i = 0; i < n; ++i) last = before; return Sum(last); }
      public static int InTheOuterLoop(int n) { var last = Of(0); var s = 0; for (var i = 0; i < 3; ++i) { var middle = Of(i); for (var j = 0; j < n; ++j) last = middle; s += Sum(last); } return s; }
      public static int InWhile(int n) { var whole = Of(n); var last = Of(0); var i = 0; while (i < whole.Length) { ++i; last = whole; } return Sum(last) + i; }
      public static int CopiedInTheLoop(int n) { var origin = Of(n); var s = 0; for (var i = 0; i < 2; ++i) { var fresh = (int[])origin.Clone(); fresh[0] += i; s += Sum(fresh); } return s; }
      public static int InHandler(int n) { var tried = Of(n); var last = Of(0); try { last = tried; return Third(last, n); } catch (InvalidOperationException) { return Sum(tried) + 1; } }
      public static int InFinally(int n) { var closing = Of(n); var last = Of(0); var s = 0; try { last = closing; s = Sum(last); } finally { s += closing[0]; } return s; }
      public static int BackToItself(int n) { var itself = Of(n); itself = (int[])itself.Clone(); return 7; }
      public static int GivenAnew(int n) { var again = Of(n); var last = again; again = Of(2); return Sum(last) + Sum(again); }
    }
    """;

  /// <summary>Test design 4 and 6: only one of the parts runs, or what runs later does not name the variable.</summary>
  private const string Apart = """
    using System;
    public static class Apart {
    MAKERS
      private static int Third(int[] a, int n) { if (n > 5) throw new InvalidOperationException(); return a[n % 2]; }
      public static int InBothBranches(int n) { var either = Of(n); var a = Of(0); var b = Of(1); if (n > 2) a = either; else b = either; return Sum(a) * 5 + Sum(b); }
      public static int InLaterBlock(int n) { var late = Of(n); var a = Of(0); var s = late[0]; { s += late.Length; { a = late; } } return s + Sum(a); }
      public static int InEachRun(int n) { var a = Of(0); var i = 0; do { var run = Of(i); if ((i & 1) == 0) a = run; ++i; } while (i < n); return Sum(a); }
      public static int InSection(int n) { var a = Of(0); switch (n) { case 1: { var one = Of(4); a = one; break; } case 2: { var two = Of(5); a = two; break; } default: break; } return Sum(a); }
      public static int BesideHandler(int n) { var a = Of(0); try { var inside = Of(n); a = inside; return Third(a, n); } catch (InvalidOperationException) { return Sum(a) + 1; } }
    }
    """;

  /// <summary>Test design 5: something else than the name reaches the elements.</summary>
  private const string Reached = """
    using System;
    using System.Collections.Generic;
    public static class Reached {
      private static readonly int[] Table = { 3, 1, 4, 1, 5, 9 };
    MAKERS
      private static IEnumerable<int> Walk(int n) { var walked = Of(n); var other = walked; foreach (var x in other) yield return x; }
      public static int ByClosure(int n) { var closed = Of(n); Func<int> f = () => closed.Length + closed[0]; var other = closed; return Sum(other) + f(); }
      public static int ByView(int n) { var viewed = Of(n); ReadOnlySpan<int> view = viewed; var other = viewed; var s = Sum(other); other = Of(1); return s + view[0] + view.Length + other.Length; }
      public static int ByAssignedView(int n) { var seen = Of(n); ReadOnlySpan<int> view = Of(2); if (n > 1) view = seen; var other = seen; other = Of(1); return view[0] * 10 + view.Length + other.Length; }
      public static int ByIterator(int n) { var s = 0; foreach (var x in Walk(n)) s = s * 3 + x; return s; }
      public static int ByTable(int n) { var primes = new[] { 2, 3, 5, 7, 11 }; var other = primes; return other[n] + Table[n]; }
      public static int ByRows(int n) { var nest = new int[n + 2][]; for (var i = 0; i < nest.Length; ++i) nest[i] = Of(i); var row = nest[n]; var s = row[0]; var other = nest; other = new int[1][] { Of(1) }; return s + row.Length + other.Length; }
      public static int CopiedRows(int n) { var deep = new int[n + 2][]; for (var i = 0; i < deep.Length; ++i) deep[i] = Of(i); var other = (int[][])deep.Clone(); other[0] = Of(2); return other[0][0] + other.Length; }
    }
    """;

  /// <summary>Test design of #4673, 1, 3 and 5: the variable gets another container before anything reads it.</summary>
  private const string Replaced = """
    using System;
    public static class Replaced {
    MAKERS
      private static int[] Mix(int[] a, int[] b) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i] * 2 + b[i]; return r; }
      public static int Rotated(int n) { var a = Of(n); var b = Mix(a, a); var c = Mix(a, b); for (var i = 0; i < n; ++i) { var made = Mix(b, c); a = b; b = c; c = made; } return Sum(a) - Sum(b) * 3 + Sum(c); }
      public static int CopiedBefore(int n) { var whole = Of(n); var other = Of(1); var kept = (int[])whole.Clone(); whole = (int[])other.Clone(); whole[0] += n; return Sum(kept) * 5 + Sum(whole) + Sum(other); }
      public static int BehindOthers(int n) { var far = Of(n); var taken = far; var s = n * 3; if (s > 4) s = Sum(taken); far = Of(s & 3); return s + Sum(far); }
      public static int BeforeReturn(int n) { var ended = Of(n); var taken = Of(0); for (var i = 0; i < 3; ++i) { taken = ended; if (i == n) return Sum(taken); ended = Of(i); } return Sum(taken) + Sum(ended); }
      public static int InsideTry(int n) { var taken = Of(0); try { var tried = Of(n); taken = tried; tried = Of(100 / (n - 2)); return Sum(taken) + Sum(tried); } catch (DivideByZeroException) { return Sum(taken) + 1; } }
      public static int InNestedLoops(int n) { var outer = Of(n); var taken = Of(0); for (var i = 0; i < 2; ++i) { for (var j = 0; j < n; ++j) { taken = outer; outer = Of(j); if (j == 1) break; } } return Sum(taken) * 7 + Sum(outer); }
    }
    """;

  /// <summary>Test design of #4673, 2 to 4: something reads the variable before it gets another container, or may.</summary>
  private const string Shown = """
    using System;
    using System.Collections.Generic;
    public static class Shown {
    MAKERS
      private static int[] Made(int[] a, int n) { if (n > 2) throw new InvalidOperationException(); return Of(a.Length); }
      public static int ByTheNewValue(int n) { var own = Of(n); var taken = own; own = Made(own, n & 1); return Sum(taken) + Sum(own); }
      public static int Between(int n) { var read = Of(n); var taken = read; var s = read.Length; read = Of(1); return Sum(taken) + Sum(read) * s; }
      public static int InOneBranch(int n) { var half = Of(n); var taken = half; if (n > 1) half = Of(1); return Sum(taken) + Sum(half); }
      public static int ByBreak(int n) { var broken = Of(n); var taken = Of(0); for (var i = 0; i < 4; ++i) { taken = broken; if (i == n) break; broken = Of(i); } return Sum(taken) * 3 + Sum(broken); }
      public static int ByContinue(int n) { var again = Of(n); var taken = Of(0); var s = 0; for (var i = 0; i < 4; ++i) { s += again[0]; taken = again; if ((i & 1) == n) { s += 5; continue; } again = Of(i); } return Sum(taken) + s; }
      public static int ByBreakOfSwitch(int n) { var chosen = Of(n); var taken = Of(0); switch (n) { case 1: taken = chosen; if (taken.Length > 1) break; chosen = Of(3); break; default: break; } return Sum(taken) + Sum(chosen); }
      public static int ByHandler(int n) { var caught = Of(n); var taken = Of(0); try { taken = caught; caught = Made(taken, n); return Sum(taken) + Sum(caught); } catch (InvalidOperationException) { return Sum(caught) + 1; } }
      public static int ByFinally(int n) { var final = Of(n); var taken = Of(0); var s = 0; try { try { taken = final; final = Made(taken, n); s = Sum(taken); } finally { s += Sum(final); } } catch (InvalidOperationException) { s += 2; } return s; }
      public static int BehindTheTry(int n) { var behind = Of(n); var taken = Of(0); try { taken = behind; behind = Made(taken, n); } catch (InvalidOperationException) { taken = Of(2); } return Sum(taken) + Sum(behind); }
      public static int ByTheLoopItself(int n) { var walked = new List<int>(Of(n)); var taken = new List<int>(); var s = 0; foreach (var x in walked) { s = s * 3 + x; taken = walked; walked = new List<int>(Of(1)); } return s + taken.Count * 10 + taken[0] + walked.Count; }
      public static int ByTheLoopAlone(int n) { var gone = new List<int>(Of(n)); var s = 0; foreach (var x in gone) { var taken = gone; s = s * 3 + x + taken.Count; gone = new List<int>(Of(1)); if (x > 1) break; } return s; }
    }
    """;

  /// <summary>The checks of the build: MinGW has no library of the sanitizers, there the assertions of libstdc++ stand alone.</summary>
  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  /// <summary>The variables the C++ of a source moves, behind the helpers, each once.</summary>
  private static string[] Moved(string text, CppStandard standard, out string source) {
    source = Check(text.Replace("MAKERS", Makers, StringComparison.Ordinal), standard, Sanitizers);
    var own = source[source.IndexOf("\n} // namespace\n", StringComparison.Ordinal)..];
    return [.. own.Split("std::move(").Skip(1).Select(rest => rest[..rest.IndexOf(')', StringComparison.Ordinal)]).Distinct()];
  }

  [Test, Category("Slow")]
  public void AContainerGivenAwayForTheLastTime_IsMoved([Values] CppStandard standard) {
    var moved = Moved(Given, standard, out var source);
    Assert.Multiple(() => {
      Assert.That(moved, Is.EquivalentTo(new[] { "right", "next", "first", "data", "row", "item", "source", "numbers" }));
      Assert.That(source, Does.Contain("  return made;\n"));
      Assert.That(source, Does.Contain("  return given;\n"));
    });
  }

  /// <summary>Test design 1, a global, which the frontend for C# gives no other array.</summary>
  [Test, Category("Slow")]
  public void AContainerGivenToAGlobal_IsMoved() {
    var (list, number) = (IrType.List(IrType.I32), L("n", IrType.I32));
    var (kept, state) = (new IrGlobal("kept", list, new IrCollection(IrCollectionOp.ListNew, list, [])), L("state", list));
    var module = new IrModule("test", [Function("give", true, IrType.I32, [number], [
      new IrDeclare(state, new IrCollection(IrCollectionOp.ListNew, list, [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(state), R(number)])),
      new IrGlobalAssign(kept, R(state)),
      new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrGlobalRef(kept), I(0)]))
    ])]) with { Globals = [kept] };
    var profile = CppProfile.Default;
    Assert.That(Source(module, profile), Does.Contain("kept = std::move(state);"));
    Assert.That(CompileAndRun(module, profile, $"#include \"{module.Name.ToLowerInvariant()}.hpp\"\n#include <iostream>\nint main() {{ std::cout << test::give(42); }}", flags: Sanitizers), Is.EqualTo("42"));
  }

  [Test, Category("Slow")]
  public void AContainerReadAgain_IsCopied([Values] CppStandard standard)
    => Assert.That(Moved(Again, standard, out _), Is.EquivalentTo(new[] { "same", "again" }));

  [Test, Category("Slow")]
  public void AContainerNoLaterStatementReads_IsMovedInEachPart([Values] CppStandard standard)
    => Assert.That(Moved(Apart, standard, out _), Is.EquivalentTo(new[] { "either", "late", "run", "one", "two", "inside" }));

  [Test, Category("Slow")]
  public void AContainerThatIsReplacedNext_IsMoved([Values] CppStandard standard) {
    var moved = Moved(Replaced, standard, out var source);
    Assert.Multiple(() => {
      Assert.That(moved, Is.EquivalentTo(new[] { "b", "c", "made", "whole", "far", "ended", "tried", "outer" }));
      Assert.That(source, Does.Contain("    a = std::move(b);\n    b = std::move(c);\n    c = std::move(made);\n"));
    });
  }

  [Test, Category("Slow")]
  public void AContainerReadBeforeItIsReplaced_IsCopied([Values] CppStandard standard)
    => Assert.That(Moved(Shown, standard, out _), Is.Empty);

  [Test, Category("Slow")]
  public void AContainerSomethingElseReaches_IsCopied([Values] CppStandard standard)
    => Assert.That(Moved(Reached, standard, out _), Is.Empty);

}
