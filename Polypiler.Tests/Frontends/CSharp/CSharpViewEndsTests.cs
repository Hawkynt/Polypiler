using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>StartsWith</c> and <c>EndsWith</c> of spans (#3454), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed partial class CSharpViewEndsTests {

  /// <summary>Whether a body reads <c>v</c>: the C# compiler of this version emits an invalid program for a view of a new array that nothing reads.</summary>
  [GeneratedRegex(@"\bv\b")]
  private static partial Regex UsesView();

  private static string Source(string body) => $$"""
    #nullable disable
    using System;
    public sealed class Box { public byte[] Kept = new byte[] { 1, 2, 3 }; public ReadOnlyMemory<byte> Seen = new byte[] { 1, 2, 9 }; }
    public static class Snippet {
      static readonly byte[] Front = { 1, 2 };
      static readonly byte[] Back = { 3, 4 };
      static readonly byte[] Whole = { 1, 2, 3, 4 };
      static int _calls;
      static byte[] Made(int n) { _calls = _calls * 10 + n; var a = new byte[n]; for (var i = 0; i < n; ++i) a[i] = (byte)(i + 1); return a; }
      public static int F(int n) { _calls = 0; var a = new byte[] { 1, 2, 3, 4 }; {{(UsesView().IsMatch(body) ? "ReadOnlySpan<byte> v = a; " : "")}}{{body}} }
    }
    """;

  /// <summary>An outcome of the compiler's build; a slice out of bounds is told apart from an index out of bounds.</summary>
  private static string Outcome(MethodInfo method, int argument) => SpanFixtures.Outcome(method, new PrototypeCall("F", [argument]));

  private static IrModule AgreesWithDotNet(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(body));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(Source(body), false);
    foreach (var argument in new[] { -1, 0, 1, 2, 3, 4, 5 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(Outcome(built.Method("F"), argument)), call.ToString());
    }

    return module;
  }

  private static IEnumerable<string> Tables(IrModule module) => module.Constants.Select(constant => constant.Name);

  private static IEnumerable<IrExpr> Nodes(IrModule module) => module.Functions.Single(function => function.Name == "F").Body.Statements.SelectMany(IrTree.Nodes);

  /// <summary>Test design 1: a signature that matches, and ones that differ in one element.</summary>
  [TestCase("return v.StartsWith(Front) ? n : -n - 9;")]
  [TestCase("return v.EndsWith(Back) ? n : -n - 9;")]
  [TestCase("return v.StartsWith(Back) ? n : -n - 9;")]
  [TestCase("return v.EndsWith(Front) ? n : -n - 9;")]
  [TestCase("a[1] = (byte)n; return v.StartsWith(Front) ? 1 : 0;")]
  [TestCase("a[0] = (byte)n; return v.StartsWith(Front) ? 1 : 0;")]
  [TestCase("a[2] = (byte)n; return v.EndsWith(Back) ? 1 : 0;")]
  [TestCase("a[3] = (byte)n; return v.EndsWith(Back) ? 1 : 0;")]
  public void Signature_IsCompared(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 2: each length of the argument and of the receiver around that of the other, zero among them.</summary>
  [TestCase("return v.StartsWith(Made(n)) ? 1 : 0;")]
  [TestCase("return Made(n).AsSpan().StartsWith(Front) ? 1 : 0;")]
  [TestCase("return Made(n).AsSpan().EndsWith(Front) ? 1 : 0;")]
  [TestCase("return Made(n).AsSpan().StartsWith(v) ? 1 : 0;")]
  [TestCase("return Made(n).AsSpan().EndsWith(v) ? 1 : 0;")]
  [TestCase("return v.StartsWith(default(ReadOnlySpan<byte>)) && v.EndsWith(ReadOnlySpan<byte>.Empty) ? n : -9;")]
  [TestCase("return ReadOnlySpan<byte>.Empty.StartsWith(Made(n)) ? 1 : 0;")]
  [TestCase("return Whole.AsSpan().EndsWith(Back) ? n : -9;")]
  [TestCase("return Front.AsSpan().EndsWith(Whole) ? n : -9;")]
  public void Lengths_AreTested(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: what the operands are.</summary>
  [TestCase("Span<byte> s = a; Span<byte> p = Made(2); return s.StartsWith(p) ? n : -9;")]
  [TestCase("return a.StartsWith(Front) ? n : -9;")]
  [TestCase("return a.AsSpan().StartsWith(new byte[] { 1, 2, 3 }) ? n : -9;")]
  [TestCase("return v.StartsWith(new byte[] { 1, (byte)n }) ? 1 : 0;")]
  [TestCase("return v.EndsWith(new byte[] { (byte)n, 4 }) ? 1 : 0;")]
  [TestCase("return v.StartsWith(\"\\u0001\\u0002\"u8) ? n : -9;")]
  [TestCase("return MemoryExtensions.StartsWith(v, Front) ? n : -9;")]
  [TestCase("return MemoryExtensions.EndsWith(a.AsSpan(), Back) ? n : -9;")]
  [TestCase("var b = new Box(); return b.Kept.AsSpan().StartsWith(Front) ? n : -9;")]
  [TestCase("var b = new Box(); return b.Seen.Span.StartsWith(Front) && !b.Seen.Span.EndsWith(Front) ? n : -9;")]
  [TestCase("var b = new Box(); return v.StartsWith(b.Kept) && !v.EndsWith(b.Seen.Span[1..]) ? n : -9;")]
  [TestCase("Span<byte> s = stackalloc byte[3]; s[2] = 4; return s[1..].EndsWith(v[^1..]) && s[2..].StartsWith(v[3..]) ? n : -9;")]
  [TestCase("return a.AsSpan(1).EndsWith(Back) && a.AsSpan(1, 2).EndsWith(Front[1..]) && !v[1..].EndsWith(a) ? n : -9;")]
  [TestCase("return v.Slice(0, 2).EndsWith(Front) && v.Slice(1, 3).EndsWith(Back) ? n : -9;")]
  public void Operands_AreViewed(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 4: the widths of the elements, and the equality of floating-point numbers.</summary>
  [TestCase("var w = new ushort[] { 7, 300, (ushort)n }; return w.AsSpan().EndsWith(new ushort[] { 300, 2 }) ? 1 : 0;")]
  [TestCase("var w = new int[] { n, 70000 }; return w.AsSpan().StartsWith(new int[] { -1 }) ? 1 : 0;")]
  [TestCase("var w = new ulong[] { ulong.MaxValue, 5 }; return w.AsSpan().StartsWith(new ulong[] { ulong.MaxValue }) ? n : -9;")]
  [TestCase("var w = new double[] { double.NaN, 0.0, n }; return w.AsSpan().StartsWith(new double[] { double.NaN, -0.0 }) ? n : -9;")]
  public void Elements_AreEqual(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 5: operands with effects, evaluated once and the receiver first.</summary>
  [TestCase("var r = Made(3).AsSpan().StartsWith(Made(2)) ? 1 : 0; return _calls * 10 + r + n;")]
  [TestCase("var r = Made(1).AsSpan().EndsWith(Made(2)) ? 1 : 0; return _calls * 10 + r + n;")]
  [TestCase("var r = n > 1 && v.StartsWith(Made(n)) ? 1 : 0; return _calls * 10 + r;")]
  [TestCase("var b = Made(3); return b.AsSpan().StartsWith(b = Front.AsSpan().ToArray()) ? b.Length + n : -9;")]
  [TestCase("var i = 0; return v[i..].StartsWith(a.AsSpan(i++, 2)) ? i + n : -9;")]
  [TestCase("var i = 0; return a.AsSpan(i++).StartsWith(Front) ? i + n : i - 9;")]
  [TestCase("var i = 0; while (i < 3 && !v[i..].StartsWith(Back)) ++i; return i + n;")]
  [TestCase("var i = 0; while (i < 9 && !v.EndsWith(Made(i))) ++i; return i + n;")]
  [TestCase("a[0] = 0; return a.AsSpan().StartsWith(new byte[] { (byte)n, Made(2)[1] }) ? _calls : -_calls;")]
  public void Effects_HappenOnce(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 5: a slice of the stack at a computed place: its bound is held and not the slice, which C# would refuse.</summary>
  [TestCase("Span<byte> s = stackalloc byte[4]; s[2] = 3; s[3] = 4; return s[Made(2).Length..].EndsWith(Back) ? _calls + n : -9;")]
  [TestCase("Span<byte> s = stackalloc byte[4]; s[2] = 3; s[3] = 4; return v.EndsWith(s.Slice(Made(2).Length, 2)) ? _calls + n : -9;")]
  [TestCase("var i = 0; return v.Slice(i, i = 2).EndsWith(Front) ? i + n : -9;")]
  public void SliceOfTheStack_HoldsItsBound(string body)
    => Assert.That(Nodes(AgreesWithDotNet(body)).OfType<IrBind>().Select(bind => bind.Local.Type), Has.All.EqualTo(IrType.I32));

  /// <summary>Test design 6: a slice out of bounds, and none where the slice only ends at the bound.</summary>
  [TestCase("return v[n..].StartsWith(Back) ? 1 : 0;")]
  [TestCase("return v.Slice(n, 2).StartsWith(Back) ? 1 : 0;")]
  [TestCase("return v.Slice(1, n).StartsWith(Front) ? 1 : 0;")]
  [TestCase("return v[^n..].StartsWith(Back) ? 1 : 0;")]
  [TestCase("return v[..n].EndsWith(Front) ? 1 : 0;")]
  [TestCase("return a.AsSpan(n).StartsWith(Back) ? 1 : 0;")]
  [TestCase("return a.AsSpan(n, 1).StartsWith(Front) ? 1 : 0;")]
  [TestCase("return v.StartsWith(a.AsSpan(0, n)) ? 1 : 0;")]
  public void Bounds_AreChecked(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 7: a table stays a constant, whose length is one too, and nothing is held.</summary>
  [TestCase("return v.StartsWith(Front) ? n : -9;")]
  [TestCase("return v[1..].StartsWith(Front) ? n : -9;")]
  [TestCase("return Front.AsSpan().EndsWith(v) ? n : -9;")]
  public void Table_StaysAConstant(string body) {
    var module = AgreesWithDotNet(body);
    Assert.That(Tables(module), Does.Contain("Front"));
    Assert.That(Nodes(module).OfType<IrBind>(), Is.Empty);
    Assert.That(Nodes(module).OfType<IrIntrinsic>().Where(node => node.Op == IrIntrinsicOp.ViewLength).SelectMany(IrTree.Nodes).OfType<IrConstRef>(), Is.Empty);
  }

  /// <summary>Test design 8: the overloads that take one value or a comparer, and the elements that have no view.</summary>
  [TestCase("return v.StartsWith((byte)1) ? n : -9;", "MemoryExtensions.StartsWith of one value")]
  [TestCase("return v.EndsWith((byte)4) ? n : -9;", "MemoryExtensions.EndsWith of one value")]
  [TestCase("return v.StartsWith(Front, null) ? n : -9;", "MemoryExtensions.StartsWith")]
  [TestCase("return \"abc\".AsSpan().StartsWith(\"a\".AsSpan()) ? n : -9;", "System.ReadOnlySpan<char>")]
  public void OtherOverloads_AreRefused(string body, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics[0].Code, Is.EqualTo("PLY1002"));
    Assert.That(result.Diagnostics[0].Message, Does.Contain(named));
  }

}
