using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>References that walk an array without its checks (#4281), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpArrayOriginTests {

  private static string Source(string body) => $$"""
    using System; using System.Runtime.CompilerServices; using System.Runtime.InteropServices;
    public enum Mark : byte { None, One, Two }
    public struct Pair { public int A; }
    public sealed class Box { public byte[] Data = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]; public int At;
      public uint Next() { ref var data = ref MemoryMarshal.GetArrayDataReference(this.Data); var r = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref data, this.At)); this.At += 4; return r; } }
    public static class Snippet {
      private static readonly int[] Table = [5, 6, 7, 8];
      private static readonly int[] State = new int[4];
      private static int _calls;
      private static int[] Made() { ++_calls; return [1, 2, 3, 4]; }
      private static byte[] Bytes() => [1, 2, 3, 4, 5, 6, 7, 248, 249, 10, 11, 12];
      private static int Next(int i) { ++_calls; return i; }
      private static void Bump(ref int x) => x += 3;
      private static int Twice(in int x) => x * 2;
      private static int Sum(int[] s) { var r = s.Length; foreach (var x in s) r = r * 31 + x; return r; }
      private static int Sum(byte[] s) { var r = s.Length; foreach (var x in s) r = r * 31 + x; return r; }
      public static int F(int n) { _calls = 0; n &= 3; {{body}} }
    }
    """;

  private static string AgreesWithDotNet(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 1 and 2: each use, from the first to the last element.</summary>
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); return r * 10 + Unsafe.Add(ref r, n);")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); r = 9; Unsafe.Add(ref r, n) = 7; return Sum(t);")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) += 5; Unsafe.Add(ref r, 1) <<= 2; return Sum(t);")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n)++; --Unsafe.Add(ref r, 3); var x = Unsafe.Add(ref r, n)++ * 10; return Sum(t) + x;")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Bump(ref Unsafe.Add(ref r, n)); return Sum(t) + Twice(in Unsafe.Add(ref r, 2));")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); var x = Unsafe.Add(ref r, n) = 7; return Sum(t) + x;")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); ref var p = ref Unsafe.Add(ref r, n); p += 5; return Sum(t) + p;")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); ref var e = ref Unsafe.Add(ref r, 3); return Unsafe.Subtract(ref e, n) * 10 + Unsafe.Add(ref e, -n);")]
  [TestCase("var t = Made(); ref var p = ref t[1]; return Unsafe.Add(ref p, 2) * 10 + Unsafe.Subtract(ref p, 1);")]
  [TestCase("var t = Made(); return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(t), n) + MemoryMarshal.GetArrayDataReference(t);")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); return Unsafe.Add(ref Unsafe.Add(ref r, 1), n - 1);")]
  public void Use_ReachesTheElement(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: element types, offsets of other types and what the array is.</summary>
  [TestCase("var t = new byte[4]; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) = (byte)(n + 250); Unsafe.Add(ref r, n) += 10; return Sum(t);")]
  [TestCase("var t = new ushort[4]; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) -= 1; return t[n] + t[0];")]
  [TestCase("var t = new uint[] { 4000000000, 1, 2, 3 }; ref var r = ref MemoryMarshal.GetArrayDataReference(t); return (int)(Unsafe.Add(ref r, n) >> 1);")]
  [TestCase("var t = new ulong[4]; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) = ulong.MaxValue - (ulong)n; return (int)(t[n] >> 40) + (int)(t[n] & 255);")]
  [TestCase("var t = new double[4]; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) = 1.5 * n; return (int)(t[n] * 10);")]
  [TestCase("var t = new bool[4]; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) = true; return t[0] ? 1 : t[3] ? 2 : 4;")]
  [TestCase("var t = new Mark[4]; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) = Mark.Two; return (int)t[n] * 10 + (int)t[0];")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); uint u = (uint)n; return Unsafe.Add(ref r, (int)u) + Unsafe.Add(ref r, (nint)n) * 10 + Unsafe.Add(ref r, (nuint)u) * 100 + Unsafe.Add(ref r, (nuint)(uint)n) * 1000;")]
  [TestCase("ref var r = ref MemoryMarshal.GetArrayDataReference(Table); return Unsafe.Add(ref r, n) * 10 + Table[n];")]
  [TestCase("ref var r = ref MemoryMarshal.GetArrayDataReference(Table); Unsafe.Add(ref r, n) = 1; var s = Sum(Table); Table[n] = n + 5; return s;")]
  [TestCase("State[1] = 3; ref var r = ref MemoryMarshal.GetArrayDataReference(State); Unsafe.Add(ref r, n) += 2; var s = Sum(State); Array.Clear(State); return s;")]
  public void Element_IsOfAnyScalarType(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: numbers in the bytes of an array, up to the last ones they fit in.</summary>
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); return Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref r, n + 7)) + Unsafe.ReadUnaligned<short>(ref Unsafe.Add(ref r, 10));")]
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); return Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref r, n + 5)) ^ (int)Unsafe.ReadUnaligned<uint>(ref r);")]
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); var x = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref r, n + 1)); return (int)(x >> 32) ^ (int)x;")]
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, n), 0x12345678u + (uint)n); Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, 10), (ushort)0xABCD); return Sum(t);")]
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, n), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref r, 4))); return Sum(t);")]
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, n), 1.5 * n); return Sum(t) + (int)Unsafe.ReadUnaligned<double>(ref Unsafe.Add(ref r, n));")]
  [TestCase("var b = new Box(); b.At = n; var x = b.Next(); return (int)(x ^ b.Next()) + b.At;")]
  public void Bytes_HoldNumbersFromAnyIndex(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 4: a variable stays with its array and its element, and an offset is evaluated once, before the value.</summary>
  [TestCase("var t = Made(); var u = t; ref var r = ref MemoryMarshal.GetArrayDataReference(t); t = new int[4]; Unsafe.Add(ref r, n) = 9; return Sum(u) * 7 + Sum(t);")]
  [TestCase("var t = Made(); var i = n; ref var r = ref MemoryMarshal.GetArrayDataReference(t); ref var p = ref Unsafe.Add(ref r, i); i = 0; p = 9; return Sum(t) + i;")]
  [TestCase("var t = Made(); var i = 0; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, i++) = n; Unsafe.Add(ref r, i++) = i; Unsafe.Add(ref r, i++) += i; return Sum(t) + i;")]
  [TestCase("var t = Made(); var i = n; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, i) = i = 1; return Sum(t) + i;")]
  [TestCase("var t = Made(); var i = n; ref var r = ref MemoryMarshal.GetArrayDataReference(t); var x = 0; (Unsafe.Add(ref r, i), i, x) = (7, 1, i); return Sum(t) + i + x;")]
  [TestCase("var t = Made(); var i = n; ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, i) = t[1] = i += 1; return Sum(t) + i;")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, Next(n)) += Next(4) * _calls; return Sum(t) + _calls;")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); for (var i = n; i < 4; ++i) { ref var p = ref Unsafe.Add(ref r, i); p = p * 3 + r; } return Sum(t);")]
  [TestCase("ref var r = ref MemoryMarshal.GetArrayDataReference(Made()); Unsafe.Add(ref r, n) = 5; return Unsafe.Add(ref r, n) + r + _calls;")]
  public void Place_IsFoundOnce(string body) => AgreesWithDotNet(body);

  /// <summary>The copy of a match of DEFLATE byte by byte, whose source runs into what it writes.</summary>
  [Test]
  public void Match_IsCopiedByteByByte() => AgreesWithDotNet("""
    var t = new byte[16]; for (var k = 0; k < 4; ++k) t[k] = (byte)(k + 1);
    ref var output = ref MemoryMarshal.GetArrayDataReference(t);
    ref var destination = ref Unsafe.Add(ref output, 4);
    ref var source = ref Unsafe.Subtract(ref destination, n + 1);
    for (var i = 0; i < 12; ++i) Unsafe.Add(ref destination, i) = Unsafe.Add(ref source, i);
    return Sum(t);
    """);

  /// <summary>Test design 2: behind the end .NET has no defined behavior, and the module traps, not before the access.</summary>
  [TestCase("ref var p = ref Unsafe.Add(ref r, 4); return n;", false)]
  [TestCase("return Unsafe.Add(ref r, n + 4);", true)]
  [TestCase("return Unsafe.Subtract(ref r, n + 1);", true)]
  [TestCase("Unsafe.Add(ref r, n + 4) = 1; return 0;", true)]
  public void Access_BehindTheEnd_Traps(string body, bool traps) {
    var module = PrototypeFixture.Import("Snippet.cs", Source($"var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); {body}"));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [0])), Is.EqualTo(traps ? PrototypeFixture.Trap(IrTrap.IndexOutOfRange) : "0"));
  }

  /// <summary>No variable stands for a reference, and no offset is added to a start.</summary>
  [Test]
  public void Output_IndexesTheArray() {
    var written = AgreesWithDotNet("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.Add(ref r, n) = 5; return Unsafe.Add(ref r, n) + r;");
    Assert.That(written, Does.Contain("t[n] = 5;").And.Contain("return t[n] + t[0];").And.Not.Contain("Unsafe"));
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("Span<int> s = Made(); ref var r = ref s[0]; return Unsafe.Add(ref r, n);", "Unsafe.Add of a reference other than one into an array")]
  [TestCase("Span<int> s = Made(); ref var r = ref MemoryMarshal.GetReference(s); return r;", "MemoryMarshal.GetReference")]
  [TestCase("var t = Made(); return Unsafe.Add(ref t[n], 0);", "Unsafe.Add of a reference other than one into an array")]
  [TestCase("var x = n; return Unsafe.Subtract(ref x, 0);", "Unsafe.Subtract of a reference other than one into an array")]
  [TestCase("var t = Made(); return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(t), (nint)n + 1);", "Unsafe.Add by a native integer")]
  [TestCase("var t = new Pair[4]; ref var r = ref MemoryMarshal.GetArrayDataReference(t); return r.A;", "MemoryMarshal.GetArrayDataReference of the type Pair")]
  [TestCase("var t = Made(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); return Unsafe.ReadUnaligned<ushort>(ref Unsafe.As<int, byte>(ref r));", "Unsafe.ReadUnaligned of a reference other than one into an array")]
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); return Unsafe.ReadUnaligned<byte>(ref r);", "Unsafe.ReadUnaligned of")]
  [TestCase("var t = Bytes(); ref var r = ref MemoryMarshal.GetArrayDataReference(t); Unsafe.WriteUnaligned(ref r, new Pair()); return Sum(t);", "Unsafe.WriteUnaligned of Pair")]
  public void OtherReference_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

}
