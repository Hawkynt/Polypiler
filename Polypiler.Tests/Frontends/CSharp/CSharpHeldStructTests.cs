using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Read-only structs with a field no struct of the IR holds (#4417), against the C# compiler's build of the same source,
/// and what is refused by name because it would tell the class from a value.
/// </summary>
[TestFixture]
public sealed class CSharpHeldStructTests {

  private const string Chunk = "public readonly record struct Chunk(string Type, byte[] Data) { public int Length => this.Data.Length; public bool IsEnd() => this.Type == \"IEND\"; public static Chunk End() => new(\"IEND\", new byte[0]); }";

  private static IrModule AgreesWithDotNet(string types, string body)
    => CSharpAgreement.AgreesWithDotNet($"\n#nullable enable annotations\n#pragma warning disable\n{types}", $"static int B(bool b) => b ? 1 : 0; public static int F(int n) {{ {body} }}");

  /// <summary>Test design 1: the chunks of an image, made, kept in a list and an array, read and copied.</summary>
  [TestCase("var c = new Chunk(\"IDAT\", new byte[] { 1, (byte)n }); var d = c; return d.Type.Length + d.Data[1] + d.Length * 100 + B(d.IsEnd()) * 1000;")]
  [TestCase("var l = new List<Chunk>(); for (var i = 0; i < 3; ++i) l.Add(new Chunk(\"T\" + i, new byte[i])); l.Add(Chunk.End()); var s = 0; foreach (var c in l) if (!c.IsEnd()) s += c.Length + c.Type.Length; return s + B(l[3].IsEnd()) * 100;")]
  [TestCase("Chunk[] a = [new(\"a\", new byte[1]), new(\"bc\", new byte[2])]; return a[n & 1].Type.Length + a.Length * 10;")]
  [TestCase("var c = n > 1 ? new Chunk(\"a\", new byte[n]) : Chunk.End(); return c.Length;")]
  [TestCase("Chunk c; if (n > 1) c = Chunk.End(); else c = new Chunk(\"x\", new byte[3]); return c.Length;")]
  public void Chunk_IsHeld(string body) => AgreesWithDotNet(Chunk, body);

  /// <summary>Test design 2: every form of the declaration.</summary>
  [TestCase("public readonly struct Box { public string Type { get; } public int Size { get; } public Box(string type, int size) { if (size < 0) throw new ArgumentException(\"size\"); this.Type = type; this.Size = size; } public int Sum() => this.Type.Length + this.Size; }", "return new Box(\"ab\", n < 0 ? 0 : n).Sum();")]
  [TestCase("public readonly struct Box { public readonly string Type; public Box(string type) => this.Type = type; }", "return new Box(\"ab\").Type.Length + n;")]
  [TestCase("public readonly record struct Box { public string? Source { get; init; } public int Size { get; init; } }", "var b = new Box { Size = n }; var c = new Box { Source = \"abc\" }; var d = new Box(); return b.Size + (b.Source ?? \"x\").Length + c.Source.Length * 10 + B(d.Source == null) * 100;")]
  [TestCase("public readonly record struct Box(ReadOnlyMemory<byte> Data, int Index);", "return new Box(new byte[] { 1, 2, 3 }, n).Data.Length + n;")]
  [TestCase("public sealed class Item { public int V; } public readonly record struct Box(Item Value, List<int> Rest);", "var i = new Item(); var b = new Box(i, new List<int>()); i.V = n; b.Rest.Add(4); return b.Value.V + b.Rest.Count;")]
  [TestCase("public readonly record struct In(string A); public readonly record struct Box(In Value, int K);", "return new Box(new In(\"abc\"), n).Value.A.Length + n;")]
  [TestCase("public sealed class Host { private readonly record struct In(string A); public int G(int n) => new In(\"abc\").A.Length + n; }", "return new Host().G(n);")]
  [TestCase("public readonly record struct Box(string A) { public static readonly Box None = new(\"none\"); public const int Most = 4; }", "return Box.None.A.Length + Box.Most + n;")]
  [TestCase("public readonly record struct Box(string A, byte[] D, int[] E);", "return new Box(\"ab\", new byte[n + 1], [1, 2]).D.Length + n;")]
  [TestCase("public readonly struct Pair { public readonly int X; public readonly byte[] D; public Pair(int x, byte[] d) { X = x; D = d; } }", "return new Pair(n, new byte[2]).D.Length + n;")]
  public void Struct_OfEachForm(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 3: compared by the values, also in a record that holds one.</summary>
  [TestCase("public readonly record struct Rule(string Name, int Place);", "new Rule(\"a\", n)", "new Rule(\"a\", 2)")]
  [TestCase("public readonly record struct Rule(string Name, int Place); public sealed record R(int K, Rule V);", "new R(1, new Rule(\"a\", n))", "new R(1, new Rule(\"a\", 2))")]
  [TestCase("public readonly record struct In(string A); public readonly record struct Rule(In V, double D);", "new Rule(new In(\"a\"), n == 2 ? double.NaN : n)", "new Rule(new In(\"a\"), double.NaN)")]
  public void Struct_IsCompared(string types, string left, string right) => AgreesWithDotNet(types, $"return B({left} == {right}) + B({left}.Equals({right})) * 2 + B({left} != {right}) * 4;");

  /// <summary>Test design 4: one the IR holds stays a struct.</summary>
  [Test]
  public void Struct_OfNumbersStaysOne() {
    var module = AgreesWithDotNet($"{Chunk} public readonly record struct P(int X, byte[] D);", "return new P(n, new byte[2]).D.Length + Chunk.End().Length;");
    Assert.Multiple(() => {
      Assert.That(module.Types.OfType<IrStructType>().Select(type => type.Name), Is.EqualTo(new[] { "P" }));
      Assert.That(module.Types.OfType<IrClassType>().Select(type => type.Name), Is.EqualTo(new[] { "Chunk" }));
    });
  }

  /// <summary>Test design 5: what would tell the class from a value.</summary>
  [TestCase("Chunk c = default; return c.Length;", "the default value of the struct Chunk, whose text or collection is null")]
  [TestCase("var c = new Chunk(); return c.Length;", "the default value of the struct Chunk, whose text or collection is null")]
  [TestCase("var a = new Chunk[n]; return a.Length;", "the default value of the struct Chunk, whose text or collection is null")]
  [TestCase("Chunk? c = null; return c.HasValue ? 1 : 0;", "Chunk?, a struct with a text or a collection that may be absent")]
  [TestCase("var d = new Dictionary<int, Chunk>(); if (d.TryGetValue(n, out var c)) return 1; return c.Length;", "TryGetValue of a struct with a text or a collection that is read where the key is missing, which .NET sets to null")]
  [TestCase("return new Holder().C.Length;", "a field of a struct with a text or a collection that may have no value, C")]
  [TestCase("var l = new List<Plain>(); return l.IndexOf(new Plain(\"a\"));", "IndexOf of the struct Plain, which .NET compares by its fields")]
  [TestCase("var c = Chunk.End(); return ReferenceEquals(c, c) ? 1 : 0;", "ReferenceEquals of a struct")]
  [TestCase("return ReferenceEquals(null, Chunk.End()) ? 1 : 0;", "ReferenceEquals of a struct")]
  public void Use_IsRefused(string body, string construct) {
    var types = $"{Chunk} public readonly struct Plain {{ public readonly string A; public Plain(string a) {{ A = a; }} }}{(body.Contains("Holder") ? " public sealed class Holder { public Chunk C; }" : "")}";
    CSharpAgreement.IsRefused(types, $"public static int F(int n) {{ {body} }}", construct);
  }

  /// <summary>Test design 6: the structs that stay refused: one that may be written, in parts, generic, or with an operator, an indexer or a type.</summary>
  [TestCase("public record struct S(string A);", "a field of the type string of a struct")]
  [TestCase("public struct S { public string A; }", "a field of the type string of a struct")]
  [TestCase("public readonly struct S { public readonly string A; public S(string a) { A = a; } public static S operator +(S a, S b) => a; }", "a field of the type string of a struct")]
  [TestCase("public readonly struct S { public readonly string A; public S(string a) { A = a; } public char this[int i] => A[i]; }", "a field of the type string of a struct")]
  [TestCase("public readonly partial struct S { public readonly string A; public S(string a) { A = a; } }", "a partial struct")]
  [TestCase("[System.Serializable] public readonly struct S { public readonly string A; public S(string a) { A = a; } }", "the attribute System.Serializable")]
  [TestCase("public readonly struct S(string a) { public readonly string A = a; }", "a field of the type string of a struct")]
  [TestCase("public readonly struct S<T> { public readonly string A; public S(string a) { A = a; } }", "a generic struct")]
  public void Struct_IsRefused(string types, string construct) => CSharpSourceAgreement.RequireRefusal(types + " public static class Snippet { public static int F(int n) => n; }", construct);

}
