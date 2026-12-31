using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Object initializers inside an expression (#4079), held against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpObjectInitializerTests {

  private static string Source(string body, string members = "") => $$"""
    using System;
    using System.Collections.Generic;
    public class Entry(int start) {
      public Entry() : this(1) { }
      public int At = start;
      public int Size { get; set; } = 2;
      public string Name { get; init; } = "";
      public Entry Next;
      private int _twice;
      public int Twice { get => _twice; set { Snippet.Log = Snippet.Log * 10 + value; _twice = value * 2; } }
      public int Sum() => At * 100 + Size * 10 + Name.Length + _twice + (Next == null ? 0 : Next.Sum() * 7);
    }
    public sealed class Reader {
      private readonly List<Entry> _entries = [];
      public List<Entry> All { get; } = [];
      private int _pos;
      private int Read() => ++_pos;
      public Reader(int n) {
        for (var i = 0; i < n; ++i) {
          _entries.Add(new Entry { At = Read(), Size = Read() });
          this.All.Add(new Entry(i) { Name = "abc", Size = _pos++ });
        }
      }
      public int Sum() { var r = _pos; foreach (var e in _entries) r = r * 3 + e.Sum(); foreach (var e in All) r = r * 3 + e.Sum(); return r; }
    }
    public static class Snippet {
      internal static int Log;
      private static int Tick(int v) { Log = Log * 10 + v; return v; }
      private static int Of(Entry e) => e.Sum();
      private static int Of(int before, Entry e, int after) => before * 1000 + e.Sum() * 10 + after;
      {{members}}
      public static int F(int n) { Log = 0; {{body}} }
    }
    """;

  /// <summary>Test design 1: an argument, a receiver, an element.</summary>
  [TestCase("return Of(new Entry { At = n, Size = 3 });")]
  [TestCase("return Of(n, new Entry { At = n }, n + 1) + Log;")]
  [TestCase("return new Entry { At = n, Name = \"ab\" }.Sum();")]
  [TestCase("var l = new List<Entry>(); l.Add(new Entry { At = n }); l.Add(new Entry(4) { Size = n }); return l[0].Sum() + l[1].Sum();")]
  [TestCase("var l = new List<Entry> { new Entry { At = n }, new(2), new() { Size = n } }; return l[0].Sum() + l[1].Sum() * 3 + l[2].Sum() * 5;")]
  [TestCase("List<Entry> l = [new Entry { At = n }, new Entry { Size = n }]; return l[0].Sum() + l[1].Sum() * 3;")]
  [TestCase("var d = new Dictionary<int, Entry> { { 1, new Entry { At = n } } }; d[2] = new Entry { Size = n }; return d[1].Sum() + d[2].Sum();")]
  [TestCase("var e = new Entry(); e.Next = new Entry { At = n }; return e.Sum();")]
  [TestCase("return new Reader(n < 0 ? 0 : n).Sum();")]
  [TestCase("Entry e; e = new Entry { At = n }; return ((e)).Sum();")]
  public void Object_IsMadeWhereItStands(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 2: the entries, nested ones among them, are evaluated and stored one after the other.</summary>
  [TestCase("return Of(new Entry(Tick(1)) { Twice = Tick(2), At = Tick(3), Next = new Entry(Tick(4)) { Twice = Tick(5) }, Size = Tick(6) }) + Log * 100;")]
  [TestCase("var e = new Entry { At = Tick(1), Next = new Entry { Size = Tick(2), Next = new Entry { Twice = n } }, Twice = Tick(3) }; return e.Sum() + Log * 100;")]
  [TestCase("var l = new List<Entry> { new Entry(Tick(1)) { Twice = Tick(2) }, new Entry(Tick(3)) { Twice = Tick(4) } }; return l.Count + Log * 10;")]
  [TestCase("return Of(1, new Entry { Twice = Tick(2) }, Tick(3)) + Log * 100;")]
  [TestCase("var i = 0; while (Of(new Entry { Twice = Tick(i) }) < 124 + n) { if (++i > 3) continue; } return i + Log * 10;")]
  [TestCase("var k = n; return Of(k, new Entry { At = k }, k++) + k;")]
  public void Entries_AreStoredInOrder(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 3: an entry that throws leaves what stood before it done.</summary>
  [TestCase("var a = new int[2]; try { return Of(new Entry { Twice = Tick(1), At = a[n], Size = Tick(2) }); } catch (IndexOutOfRangeException) { return Log; }")]
  public void Entry_ThatThrowsEndsTheRest(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 4: not always made, or after something it could change.</summary>
  [TestCase("return n > 1 ? Of(new Entry { At = n }) : 0;")]
  [TestCase("var d = new Dictionary<int, Entry> { { Tick(n), new Entry { Twice = n } } }; return d.Count;")]
  [TestCase("return n > 1 && Of(new Entry { At = n }) > 3 ? 1 : 0;")]
  [TestCase("return Of(Tick(1), new Entry { Twice = Tick(2) }, 3) + Log;")]
  [TestCase("return Log + Of(new Entry { Twice = Tick(2) });")]
  [TestCase("var k = n; return Of(k++, new Entry { At = k }, 3);")]
  [TestCase("Entry e = null; return e.Next.Sum() + Of(new Entry { At = n });")]
  [TestCase("_last = [new Entry()]; _last.Add(new Entry { Twice = n }); return _last.Count;", "private static List<Entry> _last;")]
  [TestCase("return Of(1, n > 2 ? new Entry { At = n } : null, 3);")]
  public void Object_ThatCannotMoveIsRefused(string body, string members = "") => CSharpSourceAgreement.RequireRefusal(Source(body, members), "an object initializer inside an expression");

}
