using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>IndexOf</c> and its kin and <c>CommonPrefixLength</c> of spans (#3933), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpViewSearchTests {

  private static string Source(string body) => $$"""
    using System;
    public static class Snippet {
      static readonly byte[] Table = { 1, 2, 3, 2 };
      static int _calls;
      static byte[] Made(int n) { _calls = _calls * 10 + n; var a = new byte[n]; for (var i = 0; i < n; ++i) a[i] = (byte)(i + 1); return a; }
      static byte Next(byte b) { _calls = _calls * 10 + 9; return b; }
      public static int F(int n) { _calls = 0; var a = new byte[] { 1, 2, 3, 2, 1 }; ReadOnlySpan<byte> v = a; _ = v.Length; {{body}} }
    }
    """;

  private static IrModule AgreesWithDotNet(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(body));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(Source(body), false);
    foreach (var argument in new[] { -1, 0, 1, 2, 3, 4, 5, 6 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(SpanFixtures.Outcome(built.Method("F"), call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: each member, with values that are there and values that are not.</summary>
  [TestCase("return v.IndexOf((byte)n);")]
  [TestCase("return v.LastIndexOf((byte)n);")]
  [TestCase("return v.IndexOfAny((byte)n, (byte)3);")]
  [TestCase("a[0] = a[1] = (byte)n; return v.IndexOfAnyExcept((byte)n);")]
  [TestCase("return v.Contains((byte)n) ? 1 : 0;")]
  [TestCase("return v.IndexOf(new byte[] { 2, (byte)n });")]
  [TestCase("a[3] = (byte)n; return v.CommonPrefixLength(Made(5));")]
  public void Member_FindsWhatDotNetFinds(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 2: empty spans, the ends, runs as long as the span and longer, and a run that begins twice.</summary>
  [TestCase("ReadOnlySpan<byte> e = default; return e.IndexOf((byte)n) + 10 * e.LastIndexOf((byte)n) + 100 * e.IndexOfAnyExcept((byte)n) + (e.Contains((byte)n) ? 1000 : 0);")]
  [TestCase("return v.IndexOf(ReadOnlySpan<byte>.Empty) + 10 * ReadOnlySpan<byte>.Empty.IndexOf(ReadOnlySpan<byte>.Empty) + 100 * ReadOnlySpan<byte>.Empty.IndexOf(v);")]
  [TestCase("return v.IndexOf(Made(n)) + 10 * Made(n).AsSpan().IndexOf(v[..3]);")]
  [TestCase("return new byte[] { 1, 1, 1, 2 }.AsSpan().IndexOf(new byte[] { 1, 1, 2 });")]
  [TestCase("return v.CommonPrefixLength(Made(n)) + 10 * Made(n).AsSpan().CommonPrefixLength(v);")]
  [TestCase("return v.CommonPrefixLength(default(ReadOnlySpan<byte>)) + v.CommonPrefixLength(v);")]
  public void Ends_AreFoundAsInDotNet(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: every element type, with a value whose upper bits count.</summary>
  [TestCase("sbyte", "-1"), TestCase("byte", "255"), TestCase("short", "-300"), TestCase("ushort", "65535"), TestCase("int", "-70000"), TestCase("uint", "4000000000"), TestCase("long", "-1099511627776"), TestCase("ulong", "18446744073709551615")]
  public void ElementType_IsSearched(string type, string value) => AgreesWithDotNet(
    $"var b = new {type}[] {{ 1, {value}, 7, {value} }}; ReadOnlySpan<{type}> s = b; {type} x = {value}; if (n < 0) x = 5; return s.IndexOf(x) + 5 * s.LastIndexOf(x) + 25 * s.IndexOfAnyExcept(({type})1) + 125 * s.IndexOf(s[2..]) + 625 * s.CommonPrefixLength(b.AsSpan()) + (s.Contains(x) ? 10000 : 0) + 20000 * s.IndexOfAny(x, ({type})7);");

  /// <summary>Test design 3: what the operands are.</summary>
  [TestCase("Span<byte> s = a; return s.IndexOf((byte)n) + s.LastIndexOf((byte)n);")]
  [TestCase("return Table.AsSpan().IndexOf((byte)n);")]
  [TestCase("return v.CommonPrefixLength(Table);")]
  [TestCase("return a.AsSpan(1).IndexOf(Table.AsSpan(1, 2)) + v[1..].IndexOf((byte)n);")]
  [TestCase("return v.IndexOf(\"\\u0002\\u0003\"u8);")]
  [TestCase("return MemoryExtensions.IndexOf(v, (byte)n) + MemoryExtensions.CommonPrefixLength(a.AsSpan(), v);")]
  [TestCase("Span<byte> s = stackalloc byte[4]; s[2] = (byte)n; return s.IndexOfAnyExcept((byte)0);")]
  public void Operand_IsAnyView(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 4 and 5: the receiver before the argument, and the trap of a slice outside its array.</summary>
  [TestCase("var r = Made(n).AsSpan().IndexOf(Next(2)); return r * 100 + _calls;")]
  [TestCase("return a.AsSpan(n).IndexOf((byte)1);")]
  [TestCase("return v.CommonPrefixLength(a.AsSpan(n, 3));")]
  public void Operands_AreEvaluatedInOrder(string body) => AgreesWithDotNet(body);

  /// <summary>The module has one function per member and element type, however often it is called.</summary>
  [Test]
  public void Function_IsAddedOnce() {
    var module = AgreesWithDotNet("return v.IndexOf((byte)n) + v.IndexOf((byte)2) + v.IndexOf(v) + new int[2].AsSpan().IndexOf(n);");
    Assert.That(module.Functions.Where(function => function.Name.StartsWith("IndexOf")).Select(function => (function.Name, function.IsPublic)), Is.EquivalentTo(new[] { ("IndexOfByte", false), ("IndexOfRunByte", false), ("IndexOfInt32", false) }));
  }

  /// <summary>Searches as codecs and file systems use them, one function each.</summary>
  [Test]
  public void Searches_ComputeWhatDotNetComputes() {
    const string source = """
    using System;
    public static class SpanSearches {

      // The length of the match of the data at two places, no longer than the rest behind the second.
      public static int MatchLength(byte[] data, int candidate, int position) {
        ReadOnlySpan<byte> all = data;
        return all[candidate..].CommonPrefixLength(all[position..]);
      }

      // The length of a name that zeros fill up.
      public static int NameLength(byte[] field) {
        var end = field.AsSpan().IndexOf((byte)0);
        return end < 0 ? field.Length : end;
      }

      // Where the padding at the end begins, and -1 for a field of padding alone.
      public static int LastUsed(byte[] field) => field.AsSpan().Contains((byte)1) ? field.AsSpan().LastIndexOf((byte)1) : -1;

      // The first opcode of a call or a jump.
      public static int Branch(byte[] code, int from) => code.AsSpan(from).IndexOfAny((byte)0xE8, (byte)0xE9);

      // Whether anything but zeros is there.
      public static bool IsBlank(byte[] sector) => sector.AsSpan().IndexOfAnyExcept((byte)0) < 0;

    }
    """;
    var module = PrototypeFixture.Import("SpanSearches.cs", source);
    var built = GeneratedCSharp.Compile(source, false);
    byte[] data = [1, 2, 3, 1, 2, 3, 1, 0xE9, 0, 0];
    foreach (var call in new PrototypeCall[] {
      new("MatchLength", [data, 0, 3]), new("MatchLength", [data, 1, 1]), new("MatchLength", [data, 0, 11]),
      new("NameLength", [data]), new("NameLength", [new byte[] { 1 }]), new("LastUsed", [data]), new("LastUsed", [new byte[3]]),
      new("Branch", [data, 2]), new("Branch", [data, 8]), new("IsBlank", [data]), new("IsBlank", [new byte[3]])
    })
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(SpanFixtures.Outcome(built.Method(call.Method), call)), call.ToString());
  }

  /// <summary>Test design 6: what stays refused, by name.</summary>
  [TestCase("return a.Length == 0 ? 0 : new float[2].AsSpan().IndexOf(1.5f);", "MemoryExtensions.IndexOf of float")]
  [TestCase("return new double[2].AsSpan().CommonPrefixLength(new double[2]);", "MemoryExtensions.CommonPrefixLength of double")]
  [TestCase("return v.IndexOfAny(v);", "MemoryExtensions.IndexOfAny")]
  [TestCase("return v.IndexOfAnyExcept(v);", "MemoryExtensions.IndexOfAnyExcept of a set of values or with a comparer")]
  [TestCase("return v.LastIndexOf(v);", "MemoryExtensions.LastIndexOf of a set of values or with a comparer")]
  [TestCase("return v.IndexOf((byte)1, null);", "MemoryExtensions.IndexOf")]
  [TestCase("return v.IndexOfAnyExcept((byte)1, (byte)2);", "MemoryExtensions.IndexOfAnyExcept")]
  [TestCase("return v.Count((byte)1);", "MemoryExtensions.Count")]
  public void OtherSearch_IsRefused(string body, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("\n", result.Diagnostics), Does.Contain(CSharpFrontend.Unsupported).And.Contain(named));
  }

}
