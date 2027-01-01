using System;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A loop walks the container it began with, whatever its variable is given meanwhile (#4677). Every function gives the values
/// of the interpreter; the address sanitizer sees an element read behind the end of its container.
/// </summary>
[TestFixture]
public sealed class CppWalkedContainerTests {

  private const string Replaced = """
    using System.Collections.Generic;
    public sealed class Box {
      private List<int> _items = new List<int>();
      private Dictionary<int, int> _map = new Dictionary<int, int>();
      public void Fill(int n) { for (var i = 0; i <= n; ++i) { this._items.Add(n + i); this._map[i] = n; } }
      private void Reset() { this._items = new List<int>(); }
      public int Own() { var s = 0; foreach (var x in this._items) { s = s * 3 + x; this._items = new List<int>(); } return s; }
      public int Called() { var s = 0; foreach (var x in this._items) { s = s * 3 + x; this.Reset(); } return s; }
      public int Entries() { var s = 0; foreach (var x in this._map) { s = s * 3 + x.Key + x.Value; this._map = new Dictionary<int, int>(); } return s; }
    }
    public static class Replaced {
      private static List<int> Of(int n) { var r = new List<int>(); for (var i = 0; i <= n; ++i) r.Add(n + i); return r; }
      public static int ByVariable(int n) { var gone = Of(n); var s = 0; foreach (var x in gone) { s = s * 3 + x; gone = Of(1); } return s + gone.Count; }
      public static int ByBreak(int n) { var ended = Of(n); var s = 0; foreach (var x in ended) { s = s * 3 + x; ended = Of(1); if (x > 3) break; } return s + ended.Count; }
      public static int ByField(int n) { var b = new Box(); b.Fill(n); return b.Own(); }
      public static int ByMethod(int n) { var b = new Box(); b.Fill(n); return b.Called(); }
      public static int OfMap(int n) { var b = new Box(); b.Fill(n); return b.Entries(); }
      public static int OfRows(int n) { var rows = new List<List<int>>(); rows.Add(Of(n)); var s = 0; foreach (var x in rows[0]) { s = s * 3 + x; rows[0] = Of(1); } return s + rows[0].Count; }
    }
    """;

  private const string Kept = """
    using System.Collections.Generic;
    public static class Kept {
      private static List<int> Of(int n) { var r = new List<int>(); for (var i = 0; i <= n; ++i) r.Add(n + i); return r; }
      public static int Behind(int n) { var stays = Of(n); var s = 0; foreach (var x in stays) s = s * 3 + x; stays = Of(1); return s + stays.Count; }
      public static int Beside(int n) { var stays = Of(n); var other = Of(0); var s = 0; foreach (var x in stays) { s = s * 3 + x + other.Count; other = Of(x & 3); } return s; }
    }
    """;

  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  [Test, Category("Slow")]
  public void AContainerReplacedWhileItIsWalked_IsHeldByTheLoop([Values] CppStandard standard)
    => Assert.That(Check(Replaced, standard, Sanitizers).Split("const auto ply_walked"), Has.Length.EqualTo(7));

  [Test, Category("Slow")]
  public void AContainerNothingReplacesMeanwhile_StaysAValue([Values] CppStandard standard)
    => Assert.That(Check(Kept, standard, Sanitizers), Does.Not.Contain("ply_walked"));

}
