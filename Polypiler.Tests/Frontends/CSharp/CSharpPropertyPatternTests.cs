using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Property patterns (#4317), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpPropertyPatternTests {

  private static string Source(string body) => $$"""
    #nullable enable
    using System; using System.Collections.Generic;
    public enum Kind { None, One, Two }
    public interface ISized { int Size { get; } }
    public class Node : ISized { public int Value; public Node? Next; public Kind Kind { get; set; } public byte[]? Data; public string Name = "ab"; public bool Even => this.Value % 2 == 0; public int Size => this.Value + 1; public int Reads; public int Counted { get { ++this.Reads; return this.Value; } } }
    public struct Pair { public int A; public int B; public bool Same => this.A == this.B; }
    public sealed class Holder { public Node? Item; public int Changed { get { var v = this.Item is null ? 0 : 1; this.Item = null; return v; } } }
    public static class Snippet {
      private static int _calls;
      private static Node? Item(int n) { ++_calls; if (n == 0) return null; var next = new Node { Value = n + 1 }; var x = new Node { Value = n, Next = next, Kind = (Kind)(n % 3) }; if (n > 2) x.Data = new byte[n]; return x; }
      private static byte[]? Data(int n) { ++_calls; return n == 0 ? null : new byte[n - 1]; }
      public static int F(int n) { _calls = 0; n &= 7; {{body}} }
    }
    """;

  /// <summary>Test design 1 and 2: each kind of value, its limits and <c>null</c>.</summary>
  [TestCase("var d = Data(n); return d is { Length: > 2 } ? 1 : d is { Length: 2 } ? 2 : d is not { Length: 0 } ? 3 : 4;")]
  [TestCase("var d = Data(n); if (d is not { Length: >= 3 }) return -1; return d.Length;")]
  [TestCase("var s = \"abcdefg\".Substring(0, n); return s is { Length: 0 } ? 1 : s is { Length: > 3 and < 6 } ? 2 : 3;")]
  [TestCase("var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i); return l is { Count: > 4 } ? 1 : l is { Count: 0 } ? 2 : 3;")]
  [TestCase("ReadOnlySpan<byte> s = new byte[n]; return s is { Length: > 4 } ? 1 : s is { IsEmpty: true } ? 2 : 3;")]
  [TestCase("var x = Item(n); return x is { Value: > 4 } ? 1 : x is { Value: 2 or 3, Kind: Kind.Two } ? 2 : 3;")]
  [TestCase("ISized? x = Item(n); return x is { Size: 3 } ? 1 : 2;")]
  [TestCase("var x = Item(n); return x is { Even: true } ? 1 : x is { Name: \"ab\" } ? 2 : 3;")]
  [TestCase("var p = new Pair { A = n, B = 3 }; return p is { A: 2 } ? 1 : p is { A: > 2, B: 3 } ? 2 : 3;")]
  public void Value_IsTested(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 3: the patterns of a member, and none.</summary>
  [TestCase("var x = Item(n); return x is { Next: { Value: 5 or 7 } } ? 1 : x is { Data: null } ? 2 : 3;")]
  [TestCase("var x = Item(n); return x is { Data: not null, Value: not 6 } ? 1 : x is not { Next: null } ? 2 : 3;")]
  [TestCase("var x = Item(n); return x is { Data: { Length: > 3 }, Next: { } } ? 1 : (x is ({ Value: 1 })) ? 2 : 3;")]
  [TestCase("var x = Item(n); return x is { } ? 1 : 0;")]
  [TestCase("var d = Data(n); return d is not { } ? 1 : 0;")]
  [TestCase("int? v = n > 3 ? n : null; return v is { } ? 1 : 0;")]
  public void Member_IsTested(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 4: the value is evaluated once, a getter no more often than C# runs it.</summary>
  [TestCase("var r = Item(n) is { Value: > 2, Kind: Kind.One } ? 1 : 2; return r * 10 + _calls;")]
  [TestCase("var r = Data(n) is not { Length: > 2 } ? 1 : 2; return r * 10 + _calls;")]
  [TestCase("var x = Item(n | 1)!; var r = x is { Counted: > 2 and < 6 } ? 1 : 2; return r * 10 + x.Reads;")]
  [TestCase("var h = new Holder { Item = Item(n | 1) }; var r = h.Item is { Even: false, Value: > 3 } ? 1 : 2; return r;")]
  [TestCase("var h = new Holder { Item = Item(n) }; return h is { Changed: 1, Item: null } ? 1 : 2;")]
  public void Value_IsEvaluatedOnce(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("var d = Data(n); return d is { Length: 3 } e ? e.Length : 0;", "a type pattern")]
  [TestCase("object? x = Item(n); return x is Node { Value: 3 } ? 1 : 0;", "")]
  [TestCase("var x = Item(n); return x is { Next.Value: 3 } ? 1 : 0;", "a property pattern that names a member of a member")]
  [TestCase("var x = Item(n); return x is { Value: var v } ? v : 0;", "VarPattern")]
  [TestCase("var x = Item(n); return x is { Value: _ } ? 1 : 0;", "a property pattern every value matches")]
  [TestCase("var p = new Pair { A = n }; return p is { } ? 1 : 0;", "a property pattern every value matches")]
  [TestCase("var p = new Pair { A = n }; return p is { Same: true } ? 1 : 0;", "Pair.Same in a property pattern")]
  [TestCase("var m = new Dictionary<int, int>(); return m is { Count: 0 } ? 1 : 0;", "a property pattern on")]
  [TestCase("var d = Data(n); return d switch { { Length: 3 } => 1, _ => 0 };", "")]
  [TestCase("var d = Data(n); return d is { Length: 3 } or { Length: 4 } ? 1 : 0;", "")]
  public void OtherPattern_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

}
