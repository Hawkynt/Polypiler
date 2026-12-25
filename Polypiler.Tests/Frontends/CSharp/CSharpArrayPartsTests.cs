using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>Array.Copy(source, target, length)</c>, <c>Array.Clear</c> and <c>Array.Fill</c> of a part and
/// <c>Buffer.BlockCopy</c> of bytes (#3144): what the imported module writes, and that it writes nothing where the
/// part does not fit, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpArrayPartsTests {

  private static string Source(string type, string body) => $$"""
    using System;
    public static class Snippet {
      static readonly {{type}}[] Table = { {{(type == "char" ? "(char)7, (char)8, (char)9, (char)10" : "7, 8, 9, 10")}} };
      static readonly {{type}}[] State = { ({{type}})1, ({{type}})2, ({{type}})3, ({{type}})4 };
      static int _calls;
      static int N(int n) { _calls++; return n; }
      static {{type}}[] Made({{type}}[] a) { _calls = _calls * 10 + 7; return a; }
      static void G({{type}}[] a, {{type}}[] t, int n) { {{body}} }
      public static string F(int n) { _calls = 0; for (var i = 0; i < 4; ++i) State[i] = ({{type}})i; var a = new {{type}}[] { ({{type}})1, ({{type}})2, ({{type}})3, ({{type}})4 }; var t = new {{type}}[] { ({{type}})5, ({{type}})6, ({{type}})7, ({{type}})8, ({{type}})9, ({{type}})10 }; var s = ""; try { G(a, t, n); } catch (Exception) { s = "trap"; } s += " " + _calls; foreach (var x in a) s += " " + (int)x; foreach (var x in t) s += " " + (int)x; foreach (var x in State) s += " " + (int)x; return s; }
    }
    """;

  private static IrModule AgreesWithDotNet(string type, string body, params int[] numbers) {
    var source = Source(type, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1 and 2: each call, with a length or a start at, just inside and just outside its ends.</summary>
  [TestCase("Array.Copy(a, t, n);"), TestCase("Array.Copy(t, a, n);"), TestCase("Array.Copy(a, 1, t, n, 2);"), TestCase("Array.Clear(a, 0, n);"), TestCase("Array.Clear(a, n, 1);"), TestCase("Array.Clear(a, n, 0);"), TestCase("Array.Clear(a, 1, n);")]
  [TestCase("Array.Fill(a, (byte)77, 0, n);"), TestCase("Array.Fill(a, (byte)77, n, 1);"), TestCase("Array.Fill(a, (byte)77, n, 0);"), TestCase("Array.Fill(t, a[1], 2, n);")]
  [TestCase("Buffer.BlockCopy(a, 0, t, 1, n);"), TestCase("Buffer.BlockCopy(a, n, t, 0, 1);"), TestCase("Buffer.BlockCopy(a, 0, t, n, 2);"), TestCase("Buffer.BlockCopy(Table, 1, t, 0, n);")]
  public void Part_IsThatOfDotNet(string body) => AgreesWithDotNet("byte", body, 0, 1, 3, 4, 5, 6, 7, -1, int.MinValue, int.MaxValue);

  /// <summary>Test design 1: each element type.</summary>
  [TestCase("sbyte"), TestCase("char"), TestCase("short"), TestCase("ushort"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("float"), TestCase("double")]
  public void EveryElement_IsWritten(string type) => AgreesWithDotNet(type, $"Array.Copy(a, t, n); Array.Clear(a, n, 2); Array.Fill(t, ({type})100, 3, n);", 0, 1, 2, 3);

  /// <summary>Test design 1: the calls for whole arrays stay what they were.</summary>
  [TestCase("Array.Fill(a, n);"), TestCase("Array.Clear(a);")]
  public void WholeArray_IsWrittenAsBefore(string body) => AgreesWithDotNet("int", body, 0, 5);

  /// <summary>Test design 1: signed bytes are copied as blocks too.</summary>
  [Test]
  public void SignedBytes_AreCopiedAsABlock() => AgreesWithDotNet("sbyte", "Buffer.BlockCopy(a, 1, t, 2, n);", 0, 3, 4);

  /// <summary>Test design 3: source and target are one array, also where the parts overlap.</summary>
  [TestCase("Array.Copy(t, t, n);"), TestCase("Buffer.BlockCopy(t, 0, t, 2, n);"), TestCase("Buffer.BlockCopy(t, 2, t, 0, n);")]
  public void Overlap_IsCopiedAsIfThroughABuffer(string body) => AgreesWithDotNet("byte", body, 0, 1, 3, 4, 5);

  /// <summary>Test design 3: the operands are evaluated once, from the left.</summary>
  [TestCase("Array.Copy(Made(a), Made(t), N(n));"), TestCase("Array.Clear(Made(a), N(n), N(1));"), TestCase("Array.Fill(Made(a), (byte)N(9), n, 1);"), TestCase("Array.Fill(Made(a), (byte)9, N(n), N(1));"), TestCase("Array.Fill(Made(a), (byte)N(9), N(n), N(1));")]
  [TestCase("Array.Fill(a, (byte)n, 0, n++);"), TestCase("Array.Fill(a, (byte)n, n++, 1);"), TestCase("Array.Fill(a, (a = t)[n], 1, 2);"), TestCase("Array.Fill(a, a[n], n, 1);"), TestCase("Array.Fill(a, (byte)(9 / n), 4, 1);"), TestCase("Array.Clear(a, n++, n);"), TestCase("Buffer.BlockCopy(Made(a), n++, Made(t), n++, 1);")]
  public void Operands_AreEvaluatedOnce(string body) => AgreesWithDotNet("byte", body, 0, 1, 2, 3, 4);

  /// <summary>Test design 4: a <c>static readonly</c> array is a table as the source and state as the target.</summary>
  [TestCase("Array.Copy(Table, State, n);"), TestCase("Buffer.BlockCopy(Table, 0, State, 1, n);"), TestCase("Array.Clear(State, 1, n);"), TestCase("Array.Fill(State, (byte)3, 1, n);")]
  public void ReadOnlyArray_IsATableUntilItIsWritten(string body) {
    var module = AgreesWithDotNet("byte", body, 0, 2, 3, 5);
    Assert.That(module.Globals.Select(global => global.Name), Has.Member("State").And.No.Member("Table"));
  }

  /// <summary>Test design 1: the C# written back compiles and writes the same.</summary>
  [Test]
  public void WrittenBack_WritesTheSame() {
    var module = AgreesWithDotNet("byte", "Array.Copy(a, t, n); Array.Clear(a, 1, n); Array.Fill(t, (byte)3, 4, n); Buffer.BlockCopy(t, 1, a, 0, n);", 2);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [2]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("int", "Array.Copy(a, t, 1L);", "Array.Copy"), TestCase("int", "Array.Copy(a, new long[4], n);", "Array.Copy from i32[] to i64[]"), TestCase("int", "Buffer.BlockCopy(a, 0, t, 0, n);", "Buffer.BlockCopy from i32[] to i32[]")]
  [TestCase("byte", "Buffer.BlockCopy(a, 0, new sbyte[4], 0, n);", "Buffer.BlockCopy from u8[] to i8[]"), TestCase("byte", "Buffer.BlockCopy(a, 0, new int[4], 0, n);", "Buffer.BlockCopy from u8[] to i32[]"), TestCase("byte", "Buffer.SetByte(a, n, 1);", "Buffer.SetByte")]
  [TestCase("int", "int[][] r = [a, t]; Array.Copy(r, r, 1);", "Array.Copy on an array of arrays"), TestCase("int", "int[][] r = [a, t]; Array.Clear(r, 0, 1);", "Array.Clear on an array of arrays"), TestCase("int", "int[][] r = [a, t]; Array.Fill(r, a, 0, 1);", "Array.Fill on an array of arrays")]
  [TestCase("int", "var r = new string[] { \"a\" }; Array.Fill(r, \"b\", 0, 1);", "Array.Fill of a part of str[]"), TestCase("int", "var r = new string[] { \"a\" }; Array.Clear(r, 0, 1);", "Array.Clear of a part of str[]")]
  public void OtherForms_AreRefusedByName(string type, string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(type, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
