using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Casts to <c>Span&lt;T&gt;</c>, <c>ReadOnlySpan&lt;T&gt;</c> and the memory types (#3403), against the C#
/// compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpViewCastTests {

  private static string Source(string body) => $$"""
    #nullable disable
    using System;
    public sealed class Box { public uint[] Kept = new uint[] { 9, 8 }; }
    public static class Snippet {
      static readonly byte[] Table = { 7, 200, 9 };
      static int _calls;
      static byte[] Made(int n) { ++_calls; return new byte[n]; }
      static int Sum(ReadOnlySpan<byte> v) { var s = v.Length; foreach (var b in v) s = s * 31 + b; return s; }
      static int Sum(byte[] a) => -1;
      static int Wide(ReadOnlySpan<int> v) { var s = v.Length; foreach (var b in v) s = s * 31 + b; return s; }
      public static int F(int n) { _calls = 0; var a = new byte[] { 1, 250, 3 }; {{body}} }
    }
    """;

  private static IrModule AgreesWithDotNet(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(body));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(Source(body), false);
    foreach (var argument in new[] { -1, 0, 2, 3 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static IEnumerable<string> Tables(IrModule module) => module.Constants.Select(constant => constant.Name);

  /// <summary>Test design 1: an array, at each place a value stands, the index in and out of its bounds.</summary>
  [TestCase("return ((ReadOnlySpan<byte>)a)[n];")]
  [TestCase("return ((Span<byte>)a)[n];")]
  [TestCase("return Sum((ReadOnlySpan<byte>)a) + n;")]
  [TestCase("return Sum((ReadOnlySpan<byte>)(a)) + n;")]
  [TestCase("var v = (ReadOnlySpan<byte>)a; a[0] = 5; return Sum(v) + n;")]
  [TestCase("var v = (Span<byte>)a; v[1] = 5; return Sum(a.AsSpan()) + n;")]
  [TestCase("var r = 0; foreach (var b in (ReadOnlySpan<byte>)a) r = r * 7 + b; return r + n;")]
  [TestCase("var t = new byte[3]; ((ReadOnlySpan<byte>)a).CopyTo(t); return Sum(t.AsSpan()) + n;")]
  [TestCase("var t = new uint[2]; var b = new Box(); ((ReadOnlySpan<uint>)b.Kept).CopyTo(t); return (int)t[1] + n;")]
  [TestCase("return ((ReadOnlySpan<byte>)a).SequenceEqual((ReadOnlySpan<byte>)new byte[] { 1, 250, 3 }) ? n : -n;")]
  [TestCase("return ((ReadOnlySpan<byte>)Made(3)).Length * 10 + _calls + n;")]
  [TestCase("return Sum(n > 0 ? (ReadOnlySpan<byte>)a : default);")]
  public void Array_IsViewed(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 2: the views and the memories.</summary>
  [TestCase("Span<byte> s = a; return Sum((ReadOnlySpan<byte>)s) + n;")]
  [TestCase("Span<byte> s = a; return ((Span<byte>)s)[n];")]
  [TestCase("ReadOnlySpan<byte> s = a; return Sum((ReadOnlySpan<byte>)s[1..]) + n;")]
  [TestCase("var m = (ReadOnlyMemory<byte>)a; return Sum(m.Span) + n;")]
  [TestCase("var m = (Memory<byte>)a; return Sum(((ReadOnlyMemory<byte>)m).Span) + n;")]
  public void View_IsConverted(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: a collection expression, whose type the cast gives, and the empty views.</summary>
  [TestCase("var r = 0; foreach (var x in (ReadOnlySpan<int>)[4, n, 1]) r = r * 7 + x; return r;")]
  [TestCase("return Wide((ReadOnlySpan<int>)[n >> 4, n & 15]);")]
  [TestCase("return a.AsSpan().SequenceEqual((ReadOnlySpan<byte>)[1, 250, 3]) ? n : -n;")]
  [TestCase("return Sum((ReadOnlySpan<byte>)[]) + n;")]
  [TestCase("return Sum((ReadOnlySpan<byte>)([(byte)n])) + n;")]
  [TestCase("return ((int[])[n, 2])[0] + n;")]
  [TestCase("var v = (ReadOnlySpan<byte>)[.. a]; a[0] = 9; return Sum(v) + n;")]
  [TestCase("return Sum(n > 0 ? (ReadOnlySpan<byte>)[1, 2] : default);")]
  [TestCase("return Sum((ReadOnlySpan<byte>)[1, .. a, 2]) + n;")]
  [TestCase("var s = (Span<int>)[4, 5]; s[0] = n; return Wide(s);")]
  [TestCase("return Sum((ReadOnlySpan<byte>)default) + n;")]
  [TestCase("return Sum((ReadOnlySpan<byte>)null) + n;")]
  public void Elements_AreViewed(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 4: a table of the module stays a constant under a read-only cast.</summary>
  [TestCase("return Sum((ReadOnlySpan<byte>)Table) + n;")]
  [TestCase("return ((ReadOnlySpan<byte>)(Snippet.Table))[n];")]
  [TestCase("var m = (ReadOnlyMemory<byte>)Table; return Sum(m.Span) + n;")]
  public void Table_StaysAConstant(string body) => Assert.That(Tables(AgreesWithDotNet(body)), Does.Contain("Table"));

  /// <summary>Test design 4: under a writable cast it is state.</summary>
  [Test]
  public void Table_UnderAWritableCast_IsState()
    => Assert.That(Tables(AgreesWithDotNet("var s = (Span<byte>)Table; s[0] = 7; return Sum(s) + n;")), Does.Not.Contain("Table"));

  /// <summary>Test design 5: an element type no view has, a spread of another element type, and a cast of a choice, whose arms have no type.</summary>
  [TestCase("return Wide((ReadOnlySpan<int>)[.. a]) + n;", "a spread of byte[] in ReadOnlySpan<int>")]
  [TestCase("return ((int[])(n > 0 ? [1] : [2])).Length;", "is not supported yet")]
  [TestCase("return ((ReadOnlySpan<char>)\"abc\").Length + n;", "System.ReadOnlySpan<char>")]
  [TestCase("return ((ReadOnlySpan<bool>)new bool[2]).Length + n;", "System.ReadOnlySpan<bool>")]
  public void OtherElements_AreRefused(string body, string named) => IsRefused(Source(body), named);

  /// <summary>Test design 5: a type with an operator of its own.</summary>
  [TestCase("public struct Pair { public int A; public static explicit operator Span<int>(Pair p) => new int[p.A]; }")]
  [TestCase("public sealed class Pair { public int A; public static explicit operator Span<int>(Pair p) => new int[p.A]; }")]
  public void OperatorOfTheSource_IsRefused(string pair)
    => IsRefused($"using System; {pair} public static class Snippet {{ public static int F(int n) {{ var p = new Pair {{ A = 3 }}; return ((Span<int>)p).Length + n; }} }}", "operator");

  private static void IsRefused(string source, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics[0].Code, Is.EqualTo("PLY1002"));
    Assert.That(result.Diagnostics[0].Message, Does.Contain(named));
  }

}
