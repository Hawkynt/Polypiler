using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Collections keyed by a type that is declared further down than the class with the collection (#4484).</summary>
[TestFixture]
public sealed class CSharpLaterKeyTests {

  private const string Head = "public sealed record Head(int A, int B); ";
  private const string Main = "public static class Snippet { public static int F(int n) => n < 0 ? -1 : new Reader().F(n); } ";

  private static string Reader(string members, string type = "Dictionary<Head, byte[]>")
    => $"public sealed class Reader {{ private {type} _d = new(); {members} }} ";

  private static string File(params string[] parts) => "#nullable disable\nusing System; using System.Collections.Generic; " + string.Concat(parts);

  private const string Uses = "public int F(int n) { this._d[new Head(n, 2)] = new byte[n]; return this._d.Count; }";

  private const string ByValue = "a key that is the record Head, which .NET compares by its fields";

  /// <summary>Test design 1 and 2: a record that compares by its value, behind the class, in front of it and nested in it. A key of the IR is the object itself.</summary>
  [Test]
  public void RecordAsKey_IsRefusedWhereverItIsDeclared() {
    CSharpSourceAgreement.RequireRefusal(File(Main, Reader(Uses), Head), ByValue);
    CSharpSourceAgreement.RequireRefusal(File(Head, Reader(Uses), Main), ByValue);
    CSharpSourceAgreement.RequireRefusal(File(Main, Reader(Uses + " " + Head)), ByValue);
  }

  /// <summary>Test design 3: a set, a list of dictionaries, a parameter, a record that holds one.</summary>
  [TestCase("HashSet<Head>", "public int F(int n) => this._d.Count;", Head)]
  [TestCase("List<Dictionary<Head, int>>", "public int F(int n) => this._d.Count;", Head)]
  [TestCase("List<int>", "static int G(Dictionary<Head, int> d) => d.Count; public int F(int n) => this._d.Count + G(null);", Head)]
  [TestCase("Dictionary<Head, int>", "public int F(int n) => this._d.Count;", "public sealed record Head(Inner A, int B); public sealed record Inner(int V, Head Next); ")]
  public void CollectionOfRecords_IsRefusedByName(string type, string members, string head) => CSharpSourceAgreement.RequireRefusal(File(Main, Reader(members, type), head), ByValue);

  /// <summary>Test design 3: an object of a class is a key by its identity, as in .NET, and the class may stand further down.</summary>
  [TestCase("Dictionary<Head, int>", "public int F(int n) { var h = new Head(n); this._d[h] = n; this._d[new Head(n)] = 7; h.A = 9; return this._d[h] * 10 + this._d.Count; }")]
  [TestCase("HashSet<Head>", "public int F(int n) { var h = new Head(n); this._d.Add(h); this._d.Add(new Head(n)); this._d.Add(h); return this._d.Count; }")]
  public void ObjectOfALaterClass_IsAKey(string type, string members)
    => CSharpSourceAgreement.Require(File(Main, Reader(members, type), "public sealed class Head { public int A; public Head(int a) { this.A = a; } } "));

  /// <summary>Test design 4: a key the frontend refuses for a time it holds, which it finds in a type declared further down.</summary>
  [TestCase("public sealed record Head(DateTime A, int B); ")]
  [TestCase("public sealed record Head(Inner A, int B); public sealed record Inner(DateTime T, Head Next); ")]
  [TestCase("public readonly record struct Head(Inner A, int B); public struct Inner { public DateTime T; } ")]
  [TestCase("public struct Head { public DateTime? A; } ")]
  public void KeyWithATime_IsRefusedByName(string head) {
    const string Named = "a key that is Head, which .NET compares without the kind of its DateTime";
    var reader = Reader("public int F(int n) => this._d.Count;", "Dictionary<Head, int>");
    CSharpSourceAgreement.RequireRefusal(File(Main, reader, head), Named);
    CSharpSourceAgreement.RequireRefusal(File(head, reader, Main), Named);
  }

  /// <summary>Test design 4: a struct whose field is keyed by a struct further down, which no collection of the IR is.</summary>
  [Test]
  public void StructAsKeyInAStruct_IsRefusedByName()
    => CSharpSourceAgreement.RequireRefusal(File("public struct Table { public Dictionary<Head, int> D; } public struct Head { public int A; } public static class Snippet { public static int F(int n) => n; }"), "Dictionary<Head, int>");

}
