using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>static readonly</c> tables that are passed, copied or viewed (#3080): one that is only read stays
/// a constant of the module, one whose array is handed on is an array of the module. Held against the
/// C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpWholeTableTests {

  private static string Source(string members, string types = "") => $$"""
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Linq;
    using System.Runtime.InteropServices;
    public static class Snippet { {{members}} }
    {{types}}
    """;

  private static IrModule AgreesWithDotNet(string members, string types, params int[] arguments) {
    var source = Source(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var argument in arguments) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static (int Constants, int Globals) Held(IrModule module)
    => (module.Constants.Count(constant => constant.Name.EndsWith('T')), module.Globals.Count(global => global.Name.EndsWith('T')));

  private const string Bytes = "private static readonly byte[] T = [1, 2, 3, 4, 250, 6, 7, 8, 9]; private static int Sum(ReadOnlySpan<byte> v) { var s = v.Length; foreach (var x in v) s = s * 31 + x; return s; } ";

  /// <summary>Test design 1: each way to read a table through a view or to copy it leaves it a constant.</summary>
  [TestCase("return Sum(T);")]
  [TestCase("return Sum((T));")]
  [TestCase("return Sum(Snippet.T);")]
  [TestCase("return Sum(T.AsSpan(n));")]
  [TestCase("return Sum(T.AsSpan(n, 2));")]
  [TestCase("return Sum(MemoryExtensions.AsSpan(T, n));")]
  [TestCase("return Sum(T[n..]);")]
  [TestCase("ReadOnlySpan<byte> t = T; return t[n] + t.Length;")]
  [TestCase("ReadOnlySpan<byte> t = T.AsSpan(1); return t[n];")]
  [TestCase("ReadOnlyMemory<byte> t = T; return Sum(t.Span);")]
  [TestCase("ReadOnlyMemory<byte> t = T.AsMemory(n); return Sum(t.Span);")]
  [TestCase("var a = T.ToArray(); a[0] = 9; return a[0] * 10 + T[0] + a[n];")]
  [TestCase("var a = Enumerable.ToArray(T); a[n] = 0; return Sum(a) + Sum(T);")]
  [TestCase("Span<byte> a = new byte[10]; T.CopyTo(a); return Sum(a);")]
  [TestCase("var a = new byte[10]; T.CopyTo(a.AsSpan(1)); return Sum(a);")]
  [TestCase("var a = new byte[10]; T.CopyTo(a, 1); return Sum(a);")]
  [TestCase("var a = new byte[10]; Array.Copy(T, n, a, 1, 3); return Sum(a);")]
  [TestCase("var a = new byte[9]; return a.AsSpan().SequenceEqual(T) ? 1 : 0;")]
  [TestCase("return (int)BinaryPrimitives.ReadUInt32LittleEndian(T);")]
  [TestCase("return (int)BinaryPrimitives.ReadUInt32BigEndian(T.AsSpan(n));")]
  [TestCase("return BinaryPrimitives.ReadInt16BigEndian(T.AsSpan(n, 2));")]
  [TestCase("return BitConverter.ToInt32(T, n);")]
  [TestCase("return MemoryMarshal.Read<int>(T);")]
  [TestCase("byte[] a = [.. T]; return Sum(a) + T[n];")]
  [TestCase("var a = new List<byte>(); a.AddRange(T); return a.Count + a[n];")]
  [TestCase("ArgumentNullException.ThrowIfNull(T); return T[n] + nameof(T).Length;")]
  [TestCase("var s = 0; foreach (var x in T) s += x; return s + T.Length + T[^1] + n;")]
  public void ReadOnlyUse_LeavesTheTableAConstant(string body) {
    var module = AgreesWithDotNet($"{Bytes} public static int F(int n) {{ {body} }}", "", 0, 1, 2);
    Assert.That(Held(module), Is.EqualTo((1, 0)));
  }

  /// <summary>Test design 2: each use of the array itself makes the table an array of the module.</summary>
  [TestCase("return Pass(T) + n;")]
  [TestCase("return Pass((T)) + n;")]
  [TestCase("return Pass(Snippet.T) + n;")]
  [TestCase("byte[] Give() => T; return Give()[n];")]
  [TestCase("Func<byte[]> give = () => T; return give()[n];")]
  [TestCase("var t = T; return t[n];")]
  [TestCase("byte[] t; t = T; return t[n];")]
  [TestCase("var t = n > 1 ? T : U; return t[0];")]
  [TestCase("byte[][] t = [T, U]; return t[n & 1][0];")]
  [TestCase("return T.Count(x => x > n);")]
  [TestCase("return T.Contains((byte)n) ? 1 : 0;")]
  [TestCase("return Array.IndexOf(T, (byte)n);")]
  [TestCase("return new List<byte>(T)[n];")]
  [TestCase("Span<byte> t = T; return t[n];")]
  [TestCase("var t = T.AsSpan(n); return t[0];")]
  [TestCase("return Pass(T) + Sum(T) + T.ToArray()[n] + T[n] + T.Length;")]
  public void UseOfTheArray_MakesTheTableAnArrayOfTheModule(string body) {
    var module = AgreesWithDotNet($"{Bytes} private static readonly byte[] U = {{ 77 }}; private static int Pass(byte[] v) => v[1] * v.Length; public static int F(int n) {{ {body} }}", "", 0, 1, 2);
    Assert.That(Held(module), Is.EqualTo((0, 1)));
  }

  /// <summary>Test design 3: tables of every integer type with the ends of the type, viewed, copied and passed.</summary>
  [TestCase("sbyte"), TestCase("byte"), TestCase("short"), TestCase("ushort"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong")]
  public void Table_OfEveryIntegerType(string type)
    => AgreesWithDotNet($$"""
      private static readonly {{type}}[] R = [{{type}}.MinValue, 0, 1, {{type}}.MaxValue];
      private static readonly {{type}}[] W = { {{type}}.MaxValue, 100, {{type}}.MinValue };
      private static long Sum(ReadOnlySpan<{{type}}> values) { long s = 0; foreach (var v in values) s = s * 3 + unchecked((long)v); return s; }
      private static long Last({{type}}[] values) => unchecked((long)values[^1]);
      public static long F(int n) => Sum(R) + Sum(R.ToArray()) * 7 + Last(W) + unchecked((long)R[n]);
      """, "", 0, 1, 3);

  /// <summary>Test design 3: the types no view of the IR has, or none of integers.</summary>
  [TestCase("private static readonly double[] T = [0.5, -0.0, 1e300]; private static double S(ReadOnlySpan<double> t) => t[0] + t[2]; public static double F(int n) => S(T) + T.ToArray()[n];")]
  [TestCase("private static readonly float[] T = [0.5f, -1.25f, 3]; private static float S(float[] t) => t[0] + t[2]; public static double F(int n) => S(T) + T.ToArray()[n];")]
  [TestCase("private static readonly char[] T = ['a', 'b', 'c']; private static int S(char[] t) => t[0] + t.Length; public static int F(int n) => S(T) + T[n];")]
  [TestCase("private static readonly char[] T = ['a', 'b', 'c']; public static int F(int n) { var a = T.ToArray(); a[n] = 'z'; return a[0] * 1000 + T[n]; }")]
  [TestCase("private static readonly string[] T = [\"a\", \"bcd\", \"\"]; private static int S(string[] t) => t[1].Length + t.Length; public static int F(int n) => S(T) + T[n].Length;")]
  public void Table_OfOtherTypes(string members) => AgreesWithDotNet(members, "", 0, 1, 2);

  /// <summary>Test design 4: an empty table, and starts on and past the ends of one.</summary>
  [TestCase("T.AsSpan(n)"), TestCase("T.AsSpan(n, 1)")]
  public void Start_IsCheckedAsInDotNet(string view)
    => AgreesWithDotNet($$"""
      private static readonly int[] T = [7, 8, 9]; private static readonly int[] None = [];
      private static int Length(ReadOnlySpan<int> t) => t.Length;
      public static int F(int n) { try { return Length({{view}}) + Length(None) + None.ToArray().Length; } catch (ArgumentOutOfRangeException) { return -1; } }
      """, "", -1, 0, 2, 3, 4);

  /// <summary>Test design 5: all names of the array are one array; a copy is a new one on each call.</summary>
  [TestCase("var t = T; t[n] = 50; return T[n] + Pass(T);")]
  [TestCase("Set(T, n); return T[n] * 100 + T[0];")]
  [TestCase("Span<int> t = T; t[n] = 50; return T[n];")]
  [TestCase("T.AsSpan(n).Fill(4); return T[0] + T[2];")]
  [TestCase("BinaryPrimitives.WriteInt32LittleEndian(B, 0x01020304); return B[n] + T[0];")]
  [TestCase("var a = T.ToArray(); a[n] = 50; var b = T.ToArray(); return b[n] + T[n];")]
  public void Write_IsSeenThroughEveryNameOfTheArray(string body)
    => AgreesWithDotNet($"private static readonly int[] T = [7, 8, 9]; private static readonly byte[] B = [0, 0, 0, 0]; private static int Pass(int[] v) => v[0] + v[1] * 3; private static void Set(int[] v, int n) => v[n] = 60; public static int F(int n) {{ {body} }}", "", 0);

  /// <summary>Test design 6: a table of another class, wherever that is declared, is there when a row or a call names it.</summary>
  [TestCase("Later")]
  [TestCase("Outer.Nested")]
  public void Table_OfAnotherClass(string owner) {
    const string types = """
      internal static class Later { public static readonly int[] T = [3, 4]; internal static readonly int[] V = [5]; }
      internal static class Outer { internal static class Nested { internal static readonly int[] T = [6, 7]; public static readonly int[] V = [8]; } }
      """;
    AgreesWithDotNet($"private static readonly int[][] Rows = [{owner}.T, {owner}.V, {owner}.T]; private static int First(int[] v) => v[0]; public static int F(int n) => Rows[n][0] + First({owner}.V);", types, 0, 1, 2);
    AgreesWithDotNet($"private static int First(ReadOnlySpan<int> v) => v[0]; public static int F(int n) => {owner}.T[n] + First({owner}.V);", types, 0, 1);
  }

  /// <summary>Test design 6: rows of one class that name tables of a class declared behind it, and of the class that is translated last.</summary>
  [Test]
  public void Row_NamesATableOfALaterClass() {
    const string types = """
      internal static class First { internal static readonly int[][] Rows = [Second.T, Snippet.T, Second.T]; internal static readonly int[] U = [1, 2]; }
      internal static class Second { internal static readonly int[] T = [3, 4]; }
      """;
    var module = AgreesWithDotNet("internal static readonly int[] T = [9]; private static int Sum(int[] v) => v[0] + v.Length; public static int F(int n) { First.Rows[2][0] = 30; return Sum(First.Rows[n]) + Sum(Second.T) + Sum(First.U) + T.Length; }", types, 0, 1, 2);
    Assert.That(Held(module), Is.EqualTo((0, 2)));
  }

  /// <summary>Test design 7: a row that names an array of a later class whose elements are computed; its initializer could have an effect.</summary>
  [Test]
  public void Row_OfAComputedArrayOfALaterClass_IsRefusedByName() {
    var result = CSharpFrontend.Import("Snippet.cs", Source("public static int F() => First.Rows.Length;", "internal static class First { internal static readonly int[][] Rows = [Second.T]; } internal static class Second { static int G() => 3; internal static readonly int[] T = [G()]; }"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics[0].Message, Is.EqualTo("'an initializer that reads the field T, which is not initialised before it' is not supported yet"));
  }

  /// <summary>Test design 7: what stays refused, by name.</summary>
  [TestCase("public static readonly int[] T = [1]; private static int G(int[] v) => v[0]; public static int F() => G(T);", "the static readonly array 'T' used as a value")]
  [TestCase("public static readonly int[] T = [1]; public static int F() { Span<int> t = T; return t[0]; }", "the static readonly array 'T' used as a value")]
  [TestCase("public static readonly int[] T = [1]; public static int F() => T.AsSpan()[0];", "a write to the static readonly array 'T'")]
  [TestCase("public static readonly int[] T = [1]; public static int F() => T.Count(x => x > 0);", "the static readonly array 'T' used as a value")]
  [TestCase("public static readonly byte[] T = [1, 2]; public static void F(byte[] a) { a.CopyTo(T.AsSpan()); }", "a write to the static readonly array 'T'")]
  [TestCase("public static readonly byte[] T = [1, 2]; public static void F(short x) { BinaryPrimitives.WriteInt16LittleEndian(T, x); }", "BinaryPrimitives.WriteInt16LittleEndian on the static readonly array 'T'")]
  [TestCase("private static readonly int[][] Rows = [T]; private static readonly int[] T = [1]; public static int F() => 1;", "an initializer that reads the field T, which is not initialised before it")]
  public void WhatIsLeftOut_IsRefusedByName(string members, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(members));
    Assert.That(result.Module, Is.Null);
    Assert.That((result.Diagnostics[0].Code, result.Diagnostics[0].Message), Is.EqualTo((CSharpFrontend.Unsupported, $"'{what}' is not supported yet")));
  }

  /// <summary>A public table that is only read through a span is a constant as a private one.</summary>
  [Test]
  public void PublicTable_ReadThroughASpan()
    => Assert.That(Held(AgreesWithDotNet("public static readonly int[] T = [5, 6]; private static int G(ReadOnlySpan<int> v) => v[1]; public static int F(int n) => G(T) + T.ToArray()[n];", "", 0, 1)), Is.EqualTo((1, 0)));

}
