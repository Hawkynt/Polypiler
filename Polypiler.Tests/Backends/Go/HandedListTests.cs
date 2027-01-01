using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A list handed only to functions that do not keep it stays private, and so is the parameter of a private function every
/// call gives such a list (#4500): consecutive elements are one append of a range there as well. Any other list keeps the loop.
/// </summary>
[TestFixture]
public sealed class HandedListTests {

  private const string Range = "d[p:p+n:len(d)]...)";

  /// <summary>The private function most cases call, whose loop appends consecutive elements.</summary>
  private const string Run = "static void Run(List<byte> o, byte[] d, int p, int n) { for (int i = 0; i < n; i++) o.Add(d[p + i]); } ";

  /// <summary>The Go of the members of a C# class.</summary>
  private static string Go(string members)
    => Emit(PrototypeFixture.Import("S.cs", "using System; using System.Collections.Generic; public static class S { " + members + " }"));

  private static void Joins(string members, string? why = null) => Assert.That(Go(members), Does.Contain(Range), why);

  private static void Stays(string members, string? why = null) => Assert.That(Go(members), Does.Contain("append(").And.Not.Contain(Range), why);

  [Test]
  public void AListHandedToAFunctionThatOnlyAppends_IsPrivateInBoth() {
    var text = Go(Run + "public static int F(byte[] d, int p, int n) { var o = new List<byte>(); Run(o, d, p, n); for (int i = 0; i < n; i++) o.Add(d[p + i]); return o.Count; }");
    Assert.That(text.Split(Range), Has.Length.EqualTo(3), "in the function, and in the caller behind the call");
  }

  [Test]
  public void AListHandedOn_StaysPrivate() => Assert.Multiple(() => {
    Joins(Run + "static void Twice(List<byte> o, byte[] d, int n) { o.Add(1); Run(o, d, 0, n); Run(o, d, n, n); } public static int F(byte[] d, int n) { var o = new List<byte>(); Twice(o, d, n); return o.Count; }", "through a second function");
    Joins(Run + "public static int F(byte[] d, int n) { var o = new List<byte>(); for (int k = 0; k < 3; k++) if (k != n) Run(o, d, k, n); return o.Count; }", "in a loop and a branch");
    Joins(Run + "public static int F(byte[] d, int n) { var o = new List<byte>(); Run(o, d, 1, n); Run(o, d, 1, n); return o.Count; }", "two calls of the same text");
    Joins("static void Run(List<byte> o, byte[] d, int p, int n) { for (int i = 0; i < n; i++) o.Add(d[p + i]); if (n > 1) Run(o, d, p, n - 1); } public static int F(byte[] d, int n) { var o = new List<byte>(); Run(o, d, 0, n); return o.Count; }", "a function that calls itself");
    Joins(Run + "public static int F(byte[] d, int n) { try { var o = new List<byte>(); Run(o, d, 0, n); return o.Count; } catch (IndexOutOfRangeException) { return -1; } }", "the handler cannot name the list");
    Joins(Run + "public static List<byte> F(byte[] d, int n) { var o = new List<byte>(); Run(o, d, 0, n); return o; }", "given back behind the call");
  });

  [Test]
  public void AMethodThatGetsTheList_IsAFunctionAsWell()
    => Assert.That(Emit(PrototypeFixture.Import("S.cs", "using System.Collections.Generic; public sealed class W { private readonly byte[] _d; public W(byte[] d) { this._d = d; } private void Run(List<byte> o, int p, int n) { var d = this._d; for (int i = 0; i < n; i++) o.Add(d[p + i]); } public int F(int n) { var o = new List<byte>(); this.Run(o, 1, n); return o.Count; } }")),
      Does.Contain("[p:p+n:len("));

  [Test]
  public void AListSomebodyMayReadAfterAPanic_KeepsTheLoop() => Assert.Multiple(() => {
    Stays(Run + "public static int F(byte[] d, int n) { var o = new List<byte>(); try { Run(o, d, 0, n); } catch (IndexOutOfRangeException) { } return o.Count; }", "a handler");
    Stays(Run + "public static int F(byte[] d, int n) { var o = new List<byte>(); try { Run(o, d, 0, n); } finally { o.Add(1); } return o.Count; }", "a finally");
    Stays("static void Run(List<byte> o, byte[] d, int p, int n) { try { for (int i = 0; i < n; i++) o.Add(d[p + i]); } catch (IndexOutOfRangeException) { o.Add(1); } } public static int F(byte[] d, int n) { var o = new List<byte>(); Run(o, d, 0, n); return o.Count; }", "a handler in the function");
    Stays(Run + "static void Safe(List<byte> o, byte[] d, int n) { try { Run(o, d, 0, n); } catch (IndexOutOfRangeException) { } } public static int F(byte[] d, int n) { var o = new List<byte>(); Safe(o, d, n); return o.Count; }", "a handler between the two");
  });

  [Test]
  public void AListOthersHold_KeepsTheLoop() => Assert.Multiple(() => {
    Stays("private static readonly List<byte> All = new List<byte>(); " + Run + "public static int F(byte[] d, int n) { Run(All, d, 0, n); return All.Count; }", "a list of a field");
    Stays("private static readonly List<byte> All = new List<byte>(); " + Run + "public static int F(byte[] d, int n) { var o = new List<byte>(); Run(o, d, 0, n); Run(All, d, 0, n); return All.Count + o.Count; }", "one call of two");
    Stays(Run.Replace("static void", "public static void", System.StringComparison.Ordinal) + "public static int F(byte[] d, int n) { var o = new List<byte>(); Run(o, d, 0, n); return o.Count; }", "a public function");
    Stays(Run + "public static int F(List<byte> o, byte[] d, int n) { Run(o, d, 0, n); return o.Count; }", "a parameter of a public function");
    Stays(Run + "public static int F(byte[] d, int n) { var o = new List<byte>(); Action<List<byte>, byte[], int, int> run = Run; run(o, d, 0, n); Run(o, d, 0, n); return o.Count; }", "a function value");
    Stays("static void Run(List<byte> o, List<byte> d, int p, int n) { for (int i = 0; i < n; i++) o.Add(d[p + i]); } public static int F(int n) { var o = new List<byte> { 1, 2, 3 }; Run(o, o, 0, n); return o.Count; }", "handed twice in one call");
  });

  [Test]
  public void AFunctionThatKeepsTheList_EndsThat() {
    const string kept = "private static List<byte> _all = new List<byte>(); ";
    string After(string keep, string call = "Keep(o);") => kept + keep + " public static int F(byte[] d, int p, int n) { var o = new List<byte>(); " + call + " for (int i = 0; i < n; i++) o.Add(d[p + i]); return o.Count + _all.Count; }";
    Assert.Multiple(() => {
      Joins(After("static void Keep(List<byte> o) { o.Add(1); }"), "the control: it keeps nothing");
      Stays(After("static void Keep(List<byte> o) { _all = o; }"), "a field");
      Stays(After("static void Deep(List<byte> o) { _all = o; } static void Keep(List<byte> o) { Deep(o); }"), "a function behind it");
      Stays(After("static List<byte> Keep(List<byte> o) { return o; }", "_all = Keep(o);"), "it gives the list back");
      Stays(After("static Func<int> Keep(List<byte> o) { return () => o.Count; }", "var c = Keep(o); if (c() > n) return 1;"), "a closure");
      Stays(After("static void Keep(List<byte> o) { o = new List<byte>(); _all = o; }"), "another value for it");
      Stays(After("static void Keep(ref List<byte> o) { _all = o; }", "Keep(ref o);"), "a reference");
    });
  }

  [Test]
  public void AnIterator_RunsAfterItsCall()
    => Stays("static IEnumerable<int> Run(List<byte> o, byte[] d, int p, int n) { for (int i = 0; i < n; i++) o.Add(d[p + i]); yield return n; } public static int F(byte[] d, int n) { var o = new List<byte>(); var r = Run(o, d, 0, n); int t = 0; foreach (var x in r) t += x; return t + o.Count; }");

  [Test]
  public void AnAsyncFunction_IsACall() {
    var module = PrototypeFixture.Import("S.cs", "using System.Collections.Generic; using System.Threading.Tasks; public static class S { static async Task<int> Run(List<byte> o, byte[] d, int p, int n) { for (int i = 0; i < n; i++) o.Add(d[p + i]); return n; } public static async Task<int> F(byte[] d, int n) { var o = new List<byte>(); int t = await Run(o, d, 0, n); return t + o.Count; } }");
    Assert.That(Emit(GoAsyncFunctions.Lower(module)), Does.Contain(Range));
  }

  [Test]
  public void AppendsInAPrivateFunction_AreJoinedWhereAValueMayPanic() {
    const string word = "static void Word(List<byte> o, byte[] d, int p) { o.Add(d[p]); o.Add(d[p + 1]); } ";
    Assert.Multiple(() => {
      Assert.That(Go(word + "public static int F(byte[] d, int n) { var o = new List<byte>(); Word(o, d, n); return o.Count; }"), Does.Contain("append(*o, d[p], d[p+1])"));
      Assert.That(Go(word + "public static int F(List<byte> o, byte[] d, int n) { Word(o, d, n); return o.Count; }"), Does.Contain("append(*o, d[p])"));
    });
  }

}
