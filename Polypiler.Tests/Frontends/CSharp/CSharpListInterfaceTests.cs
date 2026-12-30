using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>IReadOnlyList&lt;T&gt;</c> and its kin as the list they are given (#4049), and collections of objects in fields of classes (#4050).</summary>
[TestFixture]
public sealed class CSharpListInterfaceTests {

  private static string Source(string body, string members = "") => $$"""
    using System; using System.Collections.Generic; using System.Linq;
    public struct Pair { public int A; public byte B; }
    public class Node(int id) { public readonly int Id = id; }
    public sealed class Leaf(int id) : Node(id) { }
    public sealed class Bag {
      private readonly List<Node> _nodes = [];
      private List<string> _names = new();
      private readonly Dictionary<int, Node> _byId = new();
      private readonly HashSet<string> _seen = [];
      private readonly List<byte[]> _rows;
      public List<Pair> Pairs { get; } = [];
      public Bag(List<byte[]> rows) { this._rows = rows; }
      public IReadOnlyList<Node> Nodes => this._nodes;
      public IReadOnlyList<string> Names => this._names.AsReadOnly();
      public void Add(int id) { var n = new Node(id); this._nodes.Add(n); this._byId[id] = n; this.Pairs.Add(new Pair { A = id, B = (byte)id }); this._rows.Add([(byte)id, 7]); }
      public bool Name(string name) { this._names.Add(name); return this._seen.Add(name); }
      public void Forget() { this._names = []; }
      public int Total() { var t = this._rows.Count; foreach (var n in this._nodes) t += n.Id; foreach (var p in this.Pairs) t += p.B; foreach (var r in this._rows) t += r[1]; return t; }
      public Node Find(int id) => this._byId[id];
    }
    public static class Snippet {
      private static int Sum(IReadOnlyList<int> v) { var r = v.Count; for (var i = 0; i < v.Count; ++i) r = r * 31 + v[i]; return r; }
      private static int Walk(IReadOnlyCollection<int> v) { var r = v.Count; foreach (var x in v) r = r * 31 + x; return r; }
      private static IReadOnlyList<int> Made(int n) { var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i * i + 1); return l; }
      private static Bag Filled(int n) { var b = new Bag([]); for (var i = 0; i < n; ++i) b.Add(i + 1); return b; }
      {{members}}
      public static int F(int n) { {{body}} }
    }
    """;

  /// <summary>Test design 1 to 4 of #4049: places, elements and sources, over none, one and several elements.</summary>
  [TestCase("return Sum(Made(n));")]
  [TestCase("return Walk(Made(n));")]
  [TestCase("var l = new List<int> { 1 }; IReadOnlyList<int> r = l; l.Add(n); return r.Count * 10 + r[1];")]
  [TestCase("IList<int> l = new List<int>(); l.Add(n); l.Insert(0, 4); l[1] += 2; l.RemoveAt(0); return l[0] * 10 + l.Count + l.IndexOf(6);")]
  [TestCase("IReadOnlyList<int> two = [n, 2]; return Sum([]) + Sum(two) * 7;")]
  [TestCase("return Sum(new int[] { n, 5 }) + Sum(new[] { n }) * 3;")]
  [TestCase("return Sum(Made(n).Select(x => x + 1).ToArray()) + Sum(Made(3).ToList());")]
  [TestCase("IReadOnlyList<string> s = [\"a\", \"bcd\"]; return s[1].Length * 10 + s.Count;")]
  [TestCase("IReadOnlyList<Pair> s = [new Pair { A = n }]; return s[0].A;")]
  [TestCase("IReadOnlyList<byte[]> s = [[1, 2], [(byte)n]]; return s[1][0] * 10 + s[0].Length;")]
  [TestCase("IReadOnlyList<Node> s = [new Node(n), new Leaf(3)]; return s[0].Id * 10 + s[1].Id;")]
  [TestCase("var l = new List<int> { 3, n }; return ((IReadOnlyList<int>)l)[1];")]
  [TestCase("return Made(n).Any(x => x == 5) ? Made(n).Count(x => x > 1) : -1;")]
  [TestCase("IReadOnlyList<int> r = n > 2 ? Made(n) : []; return Sum(r);")]
  [TestCase("var l = new List<int> { 4 }; IReadOnlyList<int> r = l.AsReadOnly(); l.Add(n); return Sum(r);")]
  public void Interface_IsTheList(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5 of #4049: an index outside, and a list changed while it is walked through its interface.</summary>
  [TestCase("return Made(3)[n];")]
  [TestCase("var l = new List<int> { 1, 2, 3 }; IReadOnlyList<int> r = l; var t = 0; foreach (var x in r) { t += x; if (x == n) l.Add(9); } return t;")]
  public void Misuse_ThrowsAsInDotNet(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 6 of #4049: what stays refused, by name.</summary>
  [TestCase("var a = new int[] { 1, n }; IReadOnlyList<int> r = a; a[0] = 7; return r[0];", "an array as System.Collections.Generic.IReadOnlyList<int>")]
  [TestCase("var a = new int[] { 1, n }; return ((IReadOnlyList<int>)a)[0];", "a cast of i32[] to System.Collections.Generic.IReadOnlyList<int>")]
  [TestCase("Func<int[]> make = () => new[] { n }; IReadOnlyList<int> r = make(); return r[0];", "an array as")]
  [TestCase("IReadOnlyList<Node> r = new List<Leaf> { new(n) }; return r[0].Id;", "System.Collections.Generic.List<Leaf> as System.Collections.Generic.IReadOnlyList<Node>")]
  [TestCase("IReadOnlyCollection<int> r = new HashSet<int> { n }; return r.Count;", "System.Collections.Generic.HashSet<int> as")]
  [TestCase("ICollection<int> r = new List<int> { n }; return r.Count;", "System.Collections.Generic.ICollection<int>")]
  [TestCase("var r = new List<int> { n }.AsReadOnly(); return r.Count;", "ReadOnlyCollection<int>")]
  [TestCase("IList<int> r = new List<int> { n }; return r.IsReadOnly ? 1 : 0;", "IList<int>.IsReadOnly")]
  public void OtherSource_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

  /// <summary>The module says that an interface of a list is a list; one that names none does not.</summary>
  [Test]
  public void Module_CarriesTheCaveat() {
    Assert.That(PrototypeFixture.Import("Snippet.cs", Source("return Sum(Made(n));")).Caveats, Does.Contain(CSharpFrontend.ListInterface));
    Assert.That(PrototypeFixture.Import("Snippet.cs", "using System.Collections.Generic; public static class Snippet { public static int F(List<int> l) => l.Count; }").Caveats, Does.Not.Contain(CSharpFrontend.ListInterface));
  }

  /// <summary>Test design 1 to 5 of #4050: lists, a dictionary and a set in fields and a property.</summary>
  [TestCase("return Filled(n).Total();")]
  [TestCase("return Filled(3).Find(n).Id;")]
  [TestCase("return Filled(3).Nodes[n].Id;")]
  [TestCase("var b = Filled(n); return b.Nodes.Count * 10 + b.Pairs.Count;")]
  [TestCase("var b = Filled(1); var r = b.Name(\"x\") ? 1 : 0; r = r * 2 + (b.Name(n > 2 ? \"x\" : \"yz\") ? 1 : 0); r = r * 10 + b.Names[1].Length; b.Forget(); return r * 10 + b.Names.Count;")]
  [TestCase("var b = Filled(2); b.Pairs.Add(new Pair { A = n }); return b.Pairs[2].A + b.Pairs.Count;")]
  public void Field_HoldsACollection(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 6 of #4050: a record would compare the reference.</summary>
  [TestCase("List<string>", "a field of the type list<str>")]
  [TestCase("Dictionary<int, Node>", "a field of the type map<i32, Node")]
  public void FieldOfARecord_IsRefused(string type, string named)
    => CSharpSourceAgreement.RequireRefusal(Source("return n;").Replace("public static class Snippet", $"public sealed record Held({type} Items);\npublic static class Snippet"), named);

}
