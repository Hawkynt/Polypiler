using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>BinaryPrimitives.Write…(span, value)</c> of a value that can trap or has an effect (#3075): .NET
/// checks the span, evaluates the value and checks the size then. Held against the C# compiler's build
/// of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpEndianStoreTests {

  /// <summary>Holds the bytes, the exception and the calls the statements make against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string body, params int[] numbers) => Agrees(Source(body), numbers);

  /// <summary>The same where an array may end inside the value: the IR traps with an index outside the array then, .NET throws <c>ArgumentOutOfRangeException</c> as for the span.</summary>
  private static IrModule AgreesOnTheOutside(string body, params int[] numbers) => Agrees(Source(body).Replace("\"index\"", "\"range\""), numbers);

  private static IrModule Agrees(string source, int[] numbers) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string body) => $$"""
    using System;
    using System.Buffers.Binary;
    using System.Runtime.InteropServices;
    public static class Snippet {
      static readonly byte[] Kept = new byte[12];
      static int _calls;
      static int Call(int x) { _calls = _calls * 10 + 1; return x * 77 + 1; }
      static uint Sum(byte[] a) { _calls = _calls * 10 + 2; uint s = 9; foreach (var x in a) s = s * 31 + x; return s; }
      static byte[] Same(byte[] a) { _calls = _calls * 10 + 3; return a; }
      static void Arrow(byte[] a, uint[] s, int n) => BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(n), s[n]);
      static void G(byte[] a, uint[] s, int n) { {{body}} }
      public static string F(int n) {
        _calls = 0;
        var a = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
        var s = new uint[] { 4000000000, 2, 0x01020304 };
        for (var i = 0; i < Kept.Length; ++i) Kept[i] = 0;
        var o = "";
        try { G(a, s, n); } catch (ArgumentOutOfRangeException) { o = "range"; } catch (IndexOutOfRangeException) { o = "index"; } catch (DivideByZeroException) { o = "zero"; } catch (OverflowException) { o = "overflow"; }
        o += " " + _calls + ":";
        foreach (var x in a) o += " " + x;
        foreach (var x in Kept) o += " " + x;
        return o;
      }
    }
    """;

  /// <summary>The expressions of <c>G</c>; each check in front of a store makes one exception.</summary>
  private static List<IrExpr> Nodes(IrModule module) => [.. IrTree.Nodes(module.Functions.Single(function => function.Name == "G").Body)];

  /// <summary>Test design 1 and 4: each form of the target with an element, a call, a division and a checked conversion.</summary>
  [TestCase("a"), TestCase("a.AsSpan()"), TestCase("a.AsSpan(n)"), TestCase("a.AsSpan(n, 4)"), TestCase("a.AsSpan(n * 4, 4)"), TestCase("a.AsSpan(4)"), TestCase("a.AsSpan(8, 4)"), TestCase("MemoryExtensions.AsSpan(a, n)"), TestCase("Kept.AsSpan(n)"), TestCase("Same(a).AsSpan(n)"), TestCase("Same(a)")]
  [TestCase("new Span<byte>(a)"), TestCase("a.AsSpan(n, 6)"), TestCase("a.AsSpan(1, 3)"), TestCase("a.AsSpan(n)[2..]"), TestCase("a.AsSpan().Slice(n, 4)")]
  public void EachTarget_TakesEachValue(string target) {
    foreach (var value in new[] { "s[n]", "Sum(a)", "(uint)(60 / n)", "checked((uint)(n - 1))" })
      _ = AgreesWithDotNet($"BinaryPrimitives.WriteUInt32BigEndian({target}, {value});", -1, 0, 1, 2, 3);
  }

  /// <summary>Test design 2: the starts at the edges of the array, for values that count that they were evaluated.</summary>
  [TestCase("a.AsSpan(n)"), TestCase("a.AsSpan(n, 4)"), TestCase("a.AsSpan(n & 15, 4)"), TestCase("a.AsSpan(a.Length - n, 4)")]
  public void Boundaries_AreThoseOfDotNet(string target)
    => AgreesOnTheOutside($"BinaryPrimitives.WriteInt32LittleEndian({target}, Call(n & 7));", int.MinValue, -1, 0, 3, 4, 7, 8, 9, 12, 13, 15, int.MaxValue - 3, int.MaxValue);

  /// <summary>Test design 2: constant starts at the edges of the array.</summary>
  [TestCase("a.AsSpan(8)"), TestCase("a.AsSpan(9)"), TestCase("a.AsSpan(12)"), TestCase("a.AsSpan(13)"), TestCase("a.AsSpan(8, 4)"), TestCase("a.AsSpan(9, 4)"), TestCase("a.AsSpan(int.MaxValue, 4)"), TestCase("a.AsSpan(int.MaxValue - 4, 4)"), TestCase("a.AsSpan(-1, 4)"), TestCase("a.AsSpan(-1)")]
  public void ConstantStarts_AreThoseOfDotNet(string target)
    => AgreesOnTheOutside($"BinaryPrimitives.WriteInt32LittleEndian({target}, Call(n));", 1);

  /// <summary>Test design 3: each member, in both byte orders.</summary>
  [TestCase("Int16", "short", 2), TestCase("UInt16", "ushort", 2), TestCase("Int32", "int", 4), TestCase("UInt32", "uint", 4), TestCase("Int64", "long", 8), TestCase("UInt64", "ulong", 8), TestCase("Single", "float", 4), TestCase("Double", "double", 8)]
  public void EachMember_IsStored(string member, string type, int size)
    => AgreesWithDotNet($"BinaryPrimitives.Write{member}LittleEndian(a.AsSpan(n, {size}), ({type})Call(n)); BinaryPrimitives.Write{member}BigEndian(a.AsSpan(n), ({type})s[n]);", 0, 1, 4, 8, 11);

  /// <summary>Test design 1: <c>MemoryMarshal.Write</c>, which takes a view.</summary>
  [TestCase("MemoryMarshal.Write(a.AsSpan(n), s[n]);"), TestCase("MemoryMarshal.Write(a.AsSpan(n * 5), Call(n));")]
  public void MarshalWrite_TakesAnyValue(string body) => AgreesWithDotNet(body, -1, 0, 1, 2, 3);

  /// <summary>Test design 5: the array and the start are evaluated once and before the value.</summary>
  [TestCase("var b = a; BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(n), (b = Kept)[0] + Call(n));"), TestCase("var p = n; BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(p, 4), Call(p = 2)); a[p] = 99;"), TestCase("var p = n; BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(p), Call(p++)); a[p] = 99;"), TestCase("var p = n; BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(p++), Call(p)); a[p] = 99;")]
  [TestCase("var b = a; BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan((b = Kept)[0] + n), Call(n));"), TestCase("BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(Call(0)), Call(n));")]
  public void TargetAndStart_AreEvaluatedFirst(string body) => AgreesOnTheOutside(body, 0, 1, 8, 9);

  /// <summary>Test design 6: how many checks stand in front of the store.</summary>
  [TestCase("var b = new byte[8]; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), s[n]); a[0] = b[4];", 0), TestCase("var b = new byte[8]; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4, 4), s[n]); a[0] = b[4];", 0), TestCase("var b = new byte[7]; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4, 4), s[n]); a[0] = b[4];", 1), TestCase("var b = new byte[7]; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), s[n]); a[0] = b[4];", 0)]
  [TestCase("var b = new byte[8]; b = a; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), s[n]);", 1), TestCase("var b = new byte[8]; for (var i = 0; i < 2; ++i) { BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), s[n]); b = a; }", 1), TestCase("var b = new byte[n + 7]; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), s[n]); a[0] = b[4];", 1), TestCase("var b = a; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), s[n]);", 1)]
  [TestCase("var b = new byte[8]; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(n), s[n]); a[0] = b[4];", 1), TestCase("BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), s[n]);", 1), TestCase("BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(n), (uint)n * 3);", 0), TestCase("BinaryPrimitives.WriteUInt32LittleEndian(a, s[n]);", 0), TestCase("BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(), s[n]);", 0)]
  public void Check_StandsOnlyWhereItIsNeeded(string body, int checks) => Assert.That(Nodes(AgreesOnTheOutside(body, 0, 1, 2, 3)).OfType<IrNew>().Count(), Is.EqualTo(checks));

  /// <summary>Test design 6: the store stays one on the array, no view is made for it.</summary>
  [Test]
  public void Store_MakesNoView()
    => Assert.That(Nodes(AgreesWithDotNet("BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(n * 4, 4), s[n]);", 0, 2, 3)), Has.None.Matches<IrExpr>(node => node.Type.IsView));

  /// <summary>Test design 7: every place a store stands.</summary>
  [TestCase("Arrow(a, s, n);"), TestCase("Action<int> w = i => BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(i), s[i]); w(n);"), TestCase("void W(int i) => BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(i, 4), s[i]); W(n);"), TestCase("for (var i = 0; i < 2; BinaryPrimitives.WriteInt32LittleEndian(a, Call(i++))) { if (i == n) continue; a[i + 4] = 50; }"), TestCase("for (var i = 0; i < 3; ++i) BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(i * 4, 4), s[i]);")]
  public void EachPlace_KeepsTheOrder(string body) => AgreesWithDotNet(body, -1, 0, 1, 2, 3);

  /// <summary>Test design 1: the C# written back compiles and gives the same.</summary>
  [TestCase("BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(n * 4, 4), s[n]);"), TestCase("BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(8), Sum(a)); BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(n)[1..], s[n]);")]
  public void WrittenBack_GivesTheSame(string body) {
    var module = AgreesWithDotNet(body, 1);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    foreach (var number in new[] { -1, 1, 3 }) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(GeneratedCSharp.CompileSource(text).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
    }
  }

  /// <summary>Test design 8: a public table as the target, and a step of a <c>for</c> that needs a check.</summary>
  [TestCase("BinaryPrimitives.WriteUInt32LittleEndian(Table, s[n]);", "the static readonly array 'Table'"), TestCase("BinaryPrimitives.WriteUInt32LittleEndian(Table.AsSpan(n), s[n]);", "the static readonly array 'Table'"), TestCase("for (var i = 0; i < 2; BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(i), Call(i++))) a[i] = 50;", "as the step of a for")]
  public void OtherForms_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body).Replace("static int _calls;", "public static readonly byte[] Table = { 1, 2, 3, 4 }; static int _calls;"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
