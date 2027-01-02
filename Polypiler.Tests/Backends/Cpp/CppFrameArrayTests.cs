using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The arrays in the frame of a C++ function: one of a known, small length that never leaves its function (#4038), or only
/// goes to and comes from functions the module alone calls (#4041), or private copies of those others may call (#4054), is
/// a <c>std::array</c>, any other one stays a <c>std::vector</c>, and both give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppFrameArrayTests {

  /// <summary>Test design 1, 2, 3, 5, 6, 8 and 9: every array of these functions is one of the frame.</summary>
  private const string InFrame = """
    using System;
    using System.Buffers.Binary;
    public enum Kind { None, Low = 3, High = 9 }
    public static class Frames {
      public static uint Schedule(int i) { var w = new uint[8]; for (var k = 0; k < 8; ++k) w[k] = (uint)(k * k + i); uint[] t = { w[1], w[7], w[3] }; t[1] ^= 5u; return t[i] + w[i]; }
      public static int Bytes(int i) { var a = new byte[3]; a[1] = (byte)(i * 100); a[2]--; return a[i] + a[1] * 1000 + a[2]; }
      public static int SignedBytes(int i) { sbyte[] a = { (sbyte)i, -128, 127 }; a[2]++; return a[i] + a[2]; }
      public static int Shorts(int i) { short[] a = { (short)i, short.MinValue, 7 }; a[1]--; return a[i] ^ a[1]; }
      public static long Longs(int i) { long[] a = { i, long.MinValue, 7 }; a[1] += i; return a[i] ^ a[1]; }
      public static ulong Words(int i) { ulong[] a = { (ulong)i, ulong.MaxValue, 7 }; a[1] += 2; return a[i] ^ a[1]; }
      public static long Doubles(int i) { double[] a = { i, 0.5, -0.0 }; a[1] *= i; return BitConverter.DoubleToInt64Bits(a[i]) ^ BitConverter.DoubleToInt64Bits(a[1]); }
      public static int Floats(int i) { float[] a = { i, 0.1f, 7f }; a[1] += i; return BitConverter.SingleToInt32Bits(a[i]); }
      public static int Truths(int i) { var a = new bool[4]; a[2] = i > 0; a[3] = !a[2]; return (a[i] ? 1 : 0) + (a[2] ? 2 : 0) + (a[3] ? 4 : 0); }
      public static int Members(int i) { var a = new Kind[3]; a[1] = Kind.High; a[2] = i > 0 ? Kind.Low : Kind.None; return (int)a[i] * 10 + (int)a[2]; }
      public static int Walked(int i) { int[] a = { i, 2, 3 }; a[0] += 4; var sum = a.Length; foreach (var x in a) sum = sum * 3 + x; for (var k = 0; k < a.Length; ++k) sum ^= a[k] << k; return sum; }
      public static int Filled(int i) { var a = new int[4]; Array.Fill(a, i + 9); a[3] = 1; var b = a[i]; Array.Clear(a); return b + a[3]; }
      public static uint Endian(int i) { var a = new byte[8]; BinaryPrimitives.WriteUInt32BigEndian(a, (uint)(0x01020304 * (i + 1))); a[5] = 9; return BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(i)); }
      public static int Viewed(int i) { var a = new int[4]; Span<int> v = a; v[i] = 6; v.Slice(1, 2).Fill(5); ReadOnlySpan<int> r = a.AsSpan(1); return a[i] * 10 + r[i]; }
      public static int Blocks(int i) { var sum = 0; { int[] a = { i, 1 }; a[1] = 5; sum += a[0] + a[1]; } { int[] a = { 7, i }; a[0]++; sum += a[1] * a[0]; } return sum; }
      public static int EveryPass(int i) { var sum = 0; for (var k = 0; k < 3; ++k) { var a = new int[2]; a[0] += k + i; a[1] += a[0]; sum = sum * 10 + a[1]; } return sum; }
      public static int One(int i) { var a = new int[1]; a[0] = 4; return a[i]; }
      public static int Above(int i) { var a = new int[2]; a[1] = i; return a[2]; }
      public static int Below(int i) { var a = new int[2]; a[1] = i; var k = -1; return a[k]; }
      public static int Stack(int i) { Span<int> a = stackalloc int[4]; a[1] = i + 3; a[2]++; return a[i] + a.Length; }
      public static int StackOfElements(int i) { Span<int> a = stackalloc int[] { i, 2, 3 }; a[1] += 3; return a[i]; }
      private static Func<int, int> Make() => x => { int[] t = { x, 6, 7 }; t[1]++; return t[x]; };
      public static int InClosure(int i) => Make()(i);
    }
    """;

  /// <summary>Test design 4, 5, 6, 7 and 9: no array of these functions is one of the frame.</summary>
  private const string OnHeap = """
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] Kept; public Box(int[] a) { Kept = a; } }
    public static class Heaps {
      private static void Raise(ref int x) => x += 3;
      private static Func<int, int> Make(int i) { var a = new int[3]; a[1] = i; return x => a[x]; }
      public static int Second(int i) { var a = new int[3]; var b = a; b[1] = 7; return a[i]; }
      public static int Assigned(int i) { var a = new int[3]; if (i > 0) a = new int[4]; a[1] = 4; return a[i]; }
      public static int Captured(int i) => Make(i)(1);
      public static int Copied(int i) { var a = new int[3]; a[1] = i; var b = new int[3]; Array.Copy(a, 0, b, 0, 3); b[1]++; return b[1] * 10 + a[1]; }
      public static int Stored(int i) { var a = new int[3]; a[1] = i; var b = new Box(a); b.Kept[1]++; return a[1]; }
      public static int Lent(int i) { var a = new int[3]; Raise(ref a[1]); return a[i]; }
      public static int Grown(int i) { var a = new List<int> { 1, 2 }; a.Add(i); return a[i]; }
      public static int Computed(int i) { var a = new int[i + 2]; a[1] = 4; return a[i]; }
      public static int Empty(int i) { var a = new int[0]; return a.Length + i; }
      public static int TwoLengths(int i) { var sum = 0; { var a = new int[2]; a[1] = i; sum += a[1]; } { var a = new int[3]; a[2] = i; sum += a[2] * a.Length; } return sum; }
      public static int OneEscapes(int i) { var sum = 0; { var a = new int[2]; a[1] = i; sum += a[1]; } { var a = new int[2]; a[1] = i; sum += new Box(a).Kept[1]; } return sum; }
      public static int Again(int i) { var a = new int[7]; a[1] = i; return i > 3 ? Again(3) + a[1] : a[1]; }
      public static int There(int i) { var a = new int[7]; a[1] = i; return i > 3 ? Back(i) + a[1] : a[1]; }
      private static int Back(int i) => There(i - 3);
      private static int Run(Func<int, int> f, int i) => f(i);
      public static int ByValue(int i) { var a = new int[7]; a[1] = i; return i > 3 ? Run(ByValue, i - 3) + a[1] : a[1]; }
      public static int AnyValue(int i) { Func<int, int> f = x => { int[] t = { x, 6, 7, 8, 9, 10, 11 }; t[1]++; return t[x]; }; return f(i) + f(0); }
      public static int StackOfLength(int i) { Span<int> a = stackalloc int[i + 2]; a[0] = 4; return a[0] + a.Length; }
      public static int StackOfNone(int i) { Span<int> a = stackalloc int[0]; return a.Length + i; }
    }
    """;

  /// <summary>What a function that is one array of <c>int</c> and one of <c>byte</c> writes of them.</summary>
  private const string Sizes = """
    using System;
    public static class Sizes {
      public static int F(int i) { var a = new int[@A]; var b = new byte[@B]; a[1] = i; b[0] = 7; return a[1] + b[0]; }
      public static int G(int i) { Span<byte> a = stackalloc byte[@A]; a[1] = 3; return a[1] + i; }
    }
    """;

  /// <summary>Test design of #4041, 1, 2, 3, 5, 7, 9 and 10: every array of these functions is one of a frame, wherever it goes.</summary>
  private const string Flowing = """
    using System;
    public sealed class Engine {
      private uint _key;
      public Engine(uint key) { _key = key; }
      private uint[] Round(uint[] s) { uint[] r = { s[1], s[0] ^ _key }; return r; }
      public uint Run(int i) { var s = Round(new uint[] { (uint)i, 9u }); s = Round(s); return s[0] * 31 + s[1]; }
    }
    public static class Flows {
      private static uint[] Split(uint x) { var r = new uint[2]; r[0] = x >> 4; r[1] = x & 15u; return r; }
      private static void Mix(uint[] s, uint k) { s[0] += k; s[1] ^= s[0]; }
      public static uint Scenario(int i) { var s = Split((uint)i + 40u); Mix(s, 3u); return s[0] * 100u + s[1]; }
      private static int Take(int[] a, int i) => a[i];
      private static int Third(int[] a) => a[2] + a.Length;
      private static int[] Give(int i) { var a = new int[3]; a[1] = i; return a; }
      private static int[] Again(int i) => Give(i + 1);
      public static int Returned(int i) => Give(i)[1];
      public static int ReturnedAt(int i) => Give(i)[i];
      public static int Outside(int i) => Give(i)[3];
      public static int Passed(int i) { var a = new int[3]; a[1] = i; return Take(a, i) + Third(a); }
      public static int PassedNew(int i) => Take(new int[] { i, 5, 6 }, i) + Third(new int[3]);
      public static int ThroughTwo(int i) { var a = Again(i); return Take(a, 1) * 10 + a[0]; }
      private static void Raise(double[] a) { a[0] += 0.5; a[2]--; }
      public static long WrittenNew(int i) { var a = new double[] { i, 2, 3 }; Raise(a); Raise(a); return BitConverter.DoubleToInt64Bits(a[0] * a[2]); }
      private static byte[] Chosen(int i) => i > 2 ? new byte[] { 1, (byte)i, 3, 4 } : Zeros();
      private static byte[] Zeros() => new byte[4];
      public static int Choice(int i) { var a = Chosen(i); return a[i] + a[1] * 10; }
      private static long[] Next(long[] s, int i) { var n = new long[2]; n[0] = s[1] * 3 + i; n[1] = s[0] - 1; return n; }
      public static long Assigned(int i) { var s = new long[2]; s[1] = i; for (var k = 0; k < 4; ++k) s = Next(s, k); s = new long[] { s[1], s[0] }; return s[0] * 1000 + s[1]; }
      private static short[] Cleared(int i) { var a = new short[2]; a[0] = 7; if (i > 1) a = new short[2]; a[1]++; return a; }
      public static int Emptied(int i) { var a = Cleared(i); return a[0] * 10 + a[1]; }
      private static ulong[] Kept(ulong[] a) => a;
      public static ulong Copied(int i) { var a = new ulong[] { (ulong)i, 4 }; var b = Kept(a); return b[0] * 10 + a[1] + b[1]; }
      public static int Swapped(int i) { int[] l = { i, 1 }, r = { 2, i }; for (var k = 0; k < 3; ++k) { var t = l; l = r; r = t; } return l[0] * 1000 + l[1] * 100 + r[0] * 10 + r[1]; }
      private static uint[] Turned(uint[] c, int k) { for (; k > 0; --k) c = new uint[] { c[1], c[0] + (uint)k }; return c; }
      public static uint ByValue(int i) { int[] table = { 4, 5, 6 }; var c = new uint[] { 7, 8 }; var d = Turned(c, i); return d[0] * 1000 + d[1] * 10 + c[0] + (uint)table[i]; }
      private static int Last(sbyte[] a) => a[0];
      public static int One(int i) => Last(new sbyte[] { (sbyte)(i * 100) });
      private static int Down(float[] a, int i) => i <= 0 ? (int)a[1] : Down(a, i - 1) + (int)a[0];
      public static int Lent(int i) { var a = new float[2]; a[0] = 1.5f; a[1] = 2.5f; return Down(a, i); }
      private static ReadOnlySpan<ushort> Tail(ushort[] a) => a.AsSpan(1);
      public static int Viewed(int i) { ushort[] a = { 1, 2, 3, (ushort)i }; var t = Tail(a); a[1] = 9; var sum = 0; foreach (var x in a) sum = sum * 10 + x; return sum + t[i] * 100000; }
      private static int Sum(char[] a) { var sum = 0; foreach (var c in a) sum += c; return sum; }
      private static bool[] Signs(int i) => new[] { i > 0, i > 1, i > 2 };
      public static int Truths(int i) => (Signs(i)[1] ? 1 : 0) + (Signs(i)[i] ? 2 : 0) + Sum(new char[] { 'a', (char)i });
      private static int Ordered(int[] a, int b) => a[0] * 10 + b;
      private static int Change(int[] a) => a[0] += 5;
      public static int InOrder(int i) { var a = new int[] { i, 0, 0 }; return Ordered(a, Change(a)) + a[0]; }
      public static int ByFields(int i) => (int)new Engine(5).Run(i);
    }
    """;

  /// <summary>Test design of #4041, 4, 6, 7 and 9: no array of these functions is one of a frame.</summary>
  private const string Leaving = """
    using System;
    using System.Collections.Generic;
    public abstract class Shape { public abstract int[] Sides(int i); public int First(int i) => Sides(i)[0]; }
    public sealed class Square : Shape { public override int[] Sides(int i) { int[] a = { i, i }; return a; } }
    public sealed class Holder { private int[] _kept; public Holder(int[] a) { _kept = a; } public int At(int i) => _kept[i]; public void Set(int i) { _kept = new int[] { i, 2, 3, 4 }; } }
    public static class Leaves {
      private static long[] _state = new long[] { 1, 2 };
      private static short[] Value(int i) { short[] a = { (short)i, 2 }; return a; }
      private static int Run(Func<int, short[]> f, int i) => f(i)[0];
      public static int ByValue(int i) => Run(Value, i);
      public static int Overridden(int i) => new Square().First(i);
      public static int Constructed(int i) { var h = new Holder(new int[] { i, 1 }); var a = h.At(0); h.Set(i); return a + h.At(3); }
      private static long Scaled(long[] a) => a[0] * 10 + a[1];
      public static long Global(int i) { _state[1] = i; return Scaled(_state) * 100 + Scaled(new long[] { i, 5 }); }
      private static ulong[] Row(int i) { ulong[] a = { (ulong)i, 5 }; return a; }
      public static ulong Element(int i) { var rows = new ulong[2][]; rows[0] = Row(i); rows[1] = Row(i + 1); return rows[0][0] * 10 + rows[1][0]; }
      private static float[] Shared(int i) { float[] a = { i, 5 }; return a; }
      public static float Captured(int i) { var a = Shared(i); Func<float> f = () => a[0]; a[0]++; return f(); }
      private static ushort Any(ushort[] a) => a[1];
      public static int TwoLengths(int i) => Any(new ushort[] { 1, (ushort)i }) * 10 + Any(new ushort[3]);
      private static int Count(sbyte[] a) => a.Length;
      public static int None(int i) => Count(new sbyte[0]) + i;
      private static uint[] Copy(uint[] a) { var b = new uint[2]; Array.Copy(a, b, 2); b[0]++; return b; }
      public static uint Copied(int i) { uint[] a = { (uint)i, 3 }; return Copy(a)[0] * 10 + a[0]; }
      private static void Replace(ref double[] a, int i) { a = new double[] { i, i + 1 }; }
      public static double Reference(int i) { var a = new double[] { 1, 2 }; Replace(ref a, i); return a[1]; }
      private static byte[] Two(int i) { byte[] a = { (byte)i, 3 }; return a; }
      public static int Viewed(int i) { var a = Two(i); ReadOnlySpan<byte> v = a; a = Two(7); return v[0] * 10 + a[0]; }
      private static char[] Down(int i) { var a = new char[13]; a[0] = (char)i; if (i > 0) a[1] = Down(i - 1)[0]; return a; }
      public static int Recursive(int i) => Down(i)[0] * 10 + Down(i)[1];
    }
    """;

  /// <summary>The room two arrays that come from functions need beside one of their caller.</summary>
  private const string Results = """
    public static class Rooms {
      private static byte[] Big(int i) { var a = new byte[@A]; a[0] = (byte)i; return a; }
      private static double[] Reals(int i) { var a = new double[@B]; a[0] = i; return a; }
      public static double F(int i) { var a = Big(i); return a[0] + Reals(i)[0]; }
    }
    """;

  [Test, Category("Slow")]
  public void AnArrayThatGoesToAndComesFromPrivateFunctions_IsInTheFrame([Values] CppStandard standard) {
    var source = Check(Flowing, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("static std::array<std::uint32_t, 2> split(std::uint32_t x)"));
      Assert.That(source, Does.Contain("static void mix(std::array<std::uint32_t, 2>& s, std::uint32_t k)"));
      Assert.That(source, Does.Contain("static std::int32_t third(const std::array<std::int32_t, 3>& a)").And.Contain("static_cast<std::uint32_t>(a[2])"), "a constant index of a parameter needs no test");
      Assert.That(source, Does.Contain("s = std::array<std::int64_t, 2>{").And.Contain("a = std::array<std::int16_t, 2>{};\n"));
      Assert.That(source, Does.Contain("ply_at(give(i), 3)"), "an index outside keeps its test");
      Assert.That(source[source.IndexOf("\n} // namespace\n", StringComparison.Ordinal)..], Does.Not.Contain("std::vector<").And.Not.Contain("std::shared_ptr<std::"), "behind the helpers");
    });
  }

  [Test, Category("Slow")]
  public void AnArrayOthersThanPrivateFunctionsHold_StaysOnTheHeap([Values] CppStandard standard) {
    var source = Check(Leaving, standard);
    Assert.That(source, Does.Not.Contain("std::array<"));
  }

  /// <summary>Test design of #4054, 1, 2, 3, 6 and 9: the calls of the module go to copies whose arrays are in a frame.</summary>
  private const string Copied = """
    using System;
    public sealed class Engine {
      private uint _key;
      public Engine(uint key) { _key = key; }
      public uint[] Turn(uint[] s) { uint[] r = { s[1], s[0] * 3u }; return r; }
      public uint[] Twice(uint[] s) { uint[] r = this.Turn(this.Turn(s)); r[0]++; return r; }
      public static uint[] Half(uint[] s) { uint[] r = { s[0] >> 1, s[1] >> 1 }; return r; }
      public uint Run(int i) { var s = this.Twice(new uint[] { (uint)i, 9u }); s = Engine.Half(s); return s[0] * 31 + (s[1] ^ _key); }
    }
    public sealed class Secret { private int _x; public Secret(int x) { _x = x; } public static int[] Open(Secret s, int i) { int[] a = { s._x, i }; return a; } }
    public static class Copies {
      public static uint[] Add(uint h, uint l, uint k) { var lo = l + k; uint[] r = { h + (lo < l ? 1u : 0u), lo }; return r; }
      public static uint Scenario(int i) { var a = Add((uint)i, 5u, 4294967295u); var b = Add(a[0], a[1], 7u); return b[0] * 100u + b[1]; }
      public static int Read(int[] a, int i) => a[i];
      public static int Reads(int i) { int[] a = { i, 4, 5 }; return Read(a, i) * 10 + Read(new int[] { 7, 8, 9 }, 1); }
      public static void Write(long[] a) { a[0] += 3; a[1]--; }
      public static long Writes(int i) { var a = new long[2]; a[0] = i; Write(a); Write(a); return a[0] * 10 + a[1]; }
      public static byte[] Outer(int i) { var a = Inner(i); a[0] += 2; return a; }
      public static byte[] Inner(int i) { byte[] a = { (byte)i, 3 }; return a; }
      public static int Chain(int i) { var a = Outer(i); return a[0] * 10 + a[1]; }
      public static int Down(float[] a, int i) => i <= 0 ? (int)a[1] : Down(a, i - 1) + (int)a[0];
      public static int Lent(int i) { var a = new float[2]; a[0] = 1.5f; a[1] = 2.5f; return Down(a, i); }
      public static int Hidden(int i) => Secret.Open(new Secret(i), 4)[0];
      public static int Methods(int i) => (int)new Engine(5).Run(i);
      public static short[] Named(int i) { short[] a = { (short)i, 2 }; return a; }
      private static int Run(Func<int, short[]> f, int i) => f(i)[0];
      public static int Value(int i) => Run(Named, i);
      public static int Beside(int i) => Named(i + 1)[0];
    }
    """;

  /// <summary>Test design of #4054, 4: a call that keeps the array stays with the function, the others go to the copy.</summary>
  private const string Apart = """
    using System;
    public sealed class Mixer {
      public uint[] Raw(int n) => new uint[n];
      public uint[] Sum(uint[] s) { uint[] r = { s[0], this.Raw(3)[0] }; return r; }
      public uint Run(int i) => this.Sum(new uint[] { (uint)i, 2u })[0];
    }
    public static class Apart {
      public static double[] Kept(int i) { double[] a = { i, 2 }; return a; }
      public static double Elements(int i) { var rows = new double[1][]; rows[0] = Kept(i); var b = Kept(i + 1); return rows[0][0] * 10 + b[0]; }
      public static int First(int[] a) => a[0];
      public static int Lengths(int i) => First(new int[i + 1]) + First(new int[] { i, 2 });
      public static uint[] Pair(uint i) { uint[] a = { i, 3u }; return a; }
      public static uint[] Around(uint i) { var a = Pair(i); a[1]++; return a; }
      public static uint OnObject(int i) => new Mixer().Run(i);
      public static uint Nested(int i) { var rows = new uint[1][]; rows[0] = Around((uint)i); return rows[0][1] * 10 + Around(7u)[0]; }
    }
    """;

  /// <summary>Test design of #4054, 4, 5 and 7: no copy of these functions would have an array in a frame.</summary>
  private const string Uncopied = """
    using System;
    public abstract class Shape { public abstract int[] Sides(int i); public int First(int i) => Sides(i)[0]; }
    public sealed class Square : Shape { public override int[] Sides(int i) { int[] a = { i, i }; return a; } }
    public sealed class Keyed { private long _key; public Keyed(long key) { _key = key; } public long[] Of(long i) { long[] a = { i ^ _key, 1 }; return a; } }
    public static class Plain {
      public static uint[] Alone(int i) { uint[] a = { (uint)i, 1u }; return a; }
      public static byte[] Sized(int i) => new byte[i + 1];
      public static int Unknown(int i) { var a = Sized(i); a[0] = 4; return a[0] + a.Length; }
      public static short[] Kept(int i) { short[] a = { (short)i, 2 }; return a; }
      public static int Element(int i) { var rows = new short[2][]; rows[0] = Kept(i); rows[1] = Kept(i + 1); return rows[0][0] * 10 + rows[1][0]; }
      public static ulong[] Down(ulong[] a, int i) => i <= 0 ? a : Down(new ulong[] { a[1], a[0] + (ulong)i, 3, 4 }, i - 1);
      public static int Recursive(int i) { var a = Down(new ulong[] { 1, 2, 3, 4 }, i); return (int)(a[0] * 100 + a[1]); }
      public static int Overridden(int i) => new Square().First(i);
      public static long WithObject(int i) => new Keyed(5).Of(i)[0];
    }
    """;

  [Test, Category("Slow")]
  public void AFunctionOthersMayCall_HasACopyWithItsArraysInTheFrame([Values] CppStandard standard) {
    var source = Check(Copied, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("static std::array<std::uint32_t, 2> add_frames(std::uint32_t h, std::uint32_t l, std::uint32_t k)"));
      Assert.That(source, Does.Contain("\nstd::vector<std::uint32_t> add(std::uint32_t h, std::uint32_t l, std::uint32_t k)"), "the function itself keeps its signature");
      Assert.That(source, Does.Contain("static std::int32_t read_frames(const std::array<std::int32_t, 3>& a, std::int32_t i)").And.Contain("static void write_frames(std::array<std::int64_t, 2>& a)"));
      Assert.That(source, Does.Contain("a = inner_frames(i);").And.Contain("a = outer_frames(i);").And.Contain("a = inner(i);"), "a copy calls copies, a function others call does not");
      Assert.That(source, Does.Contain("turn_frames(turn_frames(s))").And.Contain("down_frames(a, "), "a method on its own object, and a function that calls itself");
      Assert.That(Regex.Count(source, @"\bnamed_frames\("), Is.EqualTo(3), "the function value stays, the call beside it does not");
    });
  }

  [Test, Category("Slow")]
  public void ACallThatKeepsTheArray_LeavesTheOthersTheirCopy([Values] CppStandard standard) {
    var source = Check(Apart, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("rows[0] = std::make_shared<std::vector<double>>(kept(i));").And.Contain("std::array<double, 2> b = kept_frames("));
      Assert.That(source, Does.Contain("static std::int32_t first_frames(const std::array<std::int32_t, 2>& a)").And.Match(@"[^_]first\(ply_new_array"));
      Assert.That(source, Does.Contain("rows[0] = std::make_shared<std::vector<std::uint32_t>>(around(").And.Contain("around_frames(7u)[0]").And.Contain("a = pair_frames(i);"));
      Assert.That(source, Does.Not.Contain("sum_frames").And.Contain("this->raw(3)"), "a copy has no object to call a method on that has no copy");
    });
  }

  [Test, Category("Slow")]
  public void AFunctionWhoseCopyWouldGainNothing_HasNone([Values] CppStandard standard) {
    var source = Check(Uncopied, standard);
    Assert.That(source, Does.Not.Contain("_frames").And.Not.Contain("std::array<"));
  }

  /// <summary>Test design of #4054, 8: a function has a copy up to the limit of nodes, and none above it.</summary>
  [TestCase(0, true)]
  [TestCase(1, false)]
  public void AFunctionOfManyNodes_HasNoCopy(int more, bool isCopied) {
    var array = IrType.Array(IrType.I32);
    var n = L("n", IrType.I32);
    IrStmt end = new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [R(n), I(5)]));
    var made = Function("made", array, [n], [.. Enumerable.Range(0, CppFrameCopies.Limit + more - IrTree.Nodes(Block(end)).Count()).Select(_ => new IrExprStmt(R(n))), end]) with { IsPublic = true };
    var f = Function("f", IrType.I32, [n], [new IrReturn(new IrArrayLoad(new IrCall("made", array, [R(n)]), I(1)))]) with { IsPublic = true };
    var module = new IrModule("Nodes", [made, f]);
    Assert.That(IrTree.Nodes(made.Body).Count(), Is.EqualTo(CppFrameCopies.Limit + more));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Source(module, CppProfile.Cpp20).Contains("made_frames", StringComparison.Ordinal), Is.EqualTo(isCopied));
  }

  /// <summary>Test design of #4054, 8: the copies for one call each take a limited number of nodes; above it a call that keeps the array costs all their copy.</summary>
  [TestCase(1, true)]
  [TestCase(40, false)]
  public void ManyCalls_AreNotToldApart(int calls, bool isCopied) {
    var body = string.Concat(Enumerable.Repeat("a[0] += i * 3; ", 80));
    var source = Source(ImportCSharp($$"""
      public static class Many {
        public static int[] Made(int i) { int[] a = { i, 2 }; {{body}} return a; }
        public static int Keeps(int i) { var rows = new int[1][]; rows[0] = Made(i); return rows[0][0]; }
        public static int Uses(int i) { var sum = 0; {{string.Concat(Enumerable.Range(0, calls).Select(call => $"sum += Made(i + {call})[0]; "))}} return sum; }
      }
      """), CppProfile.Cpp20);
    Assert.That(source.Contains("made_frames", StringComparison.Ordinal), Is.EqualTo(isCopied), source);
  }

  /// <summary>
  /// Of functions only the module calls whose calls all went to their copies none is left, nor one that only such a function
  /// called: g++ and clang++ report it (#4487).
  /// </summary>
  [Test]
  public void FunctionsOnlyEmptiedOnesCall_AreGone() {
    var array = IrType.Array(IrType.I32);
    var (a, b, c, d, i, kept) = (L("a", array), L("b", array), L("c", array), L("d", array), L("i", IrType.I32), L("kept", array));
    var module = new IrModule("Emptied", [
      Function("inner$whole", IrType.I32, [a, b], new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(a), I(1)), new IrArrayLoad(R(b), I(0))))) with { IsPublic = false },
      Function("outer$whole", IrType.I32, [c, d], new IrReturn(new IrCall("inner$whole", IrType.I32, [R(c), R(d)]))) with { IsPublic = false },
      // The one array is in the frame already, the other one comes from anybody.
      Function("f", IrType.I32, [i, kept], new IrReturn(new IrCall("outer$whole", IrType.I32, [new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [R(i), I(5)]), R(kept)]))) with { IsPublic = true }
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var copied = CppFrameCopies.Run(module, new HashSet<string>());
    Assert.That(copied.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "f", "outer$wholeFrames", "inner$wholeFrames" }));
    Assert.That(IrInterpreter.Call(copied, "f", [3, new[] { 7 }]), Is.EqualTo(12));
  }

  /// <summary>Test design of #4054, 9: a name that is taken is left alone.</summary>
  [Test]
  public void ACopy_TakesAFreeName() {
    var source = Source(ImportCSharp("""
      public static class Names {
        public static int[] Made(int i) { int[] a = { i, 2 }; return a; }
        public static int MadeFrames(int i) => Made(i)[0];
      }
      """), CppProfile.Cpp20);
    Assert.That(source, Does.Match(@"static std::array<std::int32_t, 2> made_frames_?2\(").And.Contain("std::int32_t made_frames(std::int32_t i)"));
  }

  /// <summary>Every operation that takes an array takes one a call has just given, which no variable holds.</summary>
  private const string Fresh = """
    using System;
    using System.Buffers.Binary;
    public static class Calls {
      private static byte[] Four(int i) { byte[] a = { (byte)i, 2, 3, 4 }; return a; }
      private static uint[] Two(int i) => new uint[] { (uint)i, 7 };
      public static int CopiedWhole(int i) { var b = Four(i).AsSpan().ToArray(); b[1] += 5; return b[i] + b[1] * 10 + b.Length; }
      public static int CopiedPart(int i) { var b = Four(i).AsSpan(1, 2).ToArray(); return b[i] + b.Length * 10; }
      public static int CopiedInto(int i) { var b = new byte[i + 4]; Four(i).AsSpan().CopyTo(b); Four(9).CopyTo(b.AsSpan(1)); return b[0] * 10 + b[1]; }
      public static int Same(int i) => Four(i).AsSpan().SequenceEqual(Four(3)) ? 1 : 0;
      public static uint Loaded(int i) => BinaryPrimitives.ReadUInt32LittleEndian(Four(i));
      public static int Filled(int i) { Two(i).AsSpan().Fill(4u); Array.Clear(Two(i)); return Two(i).Length; }
      public static uint Walked(int i) { var sum = 0u; foreach (var x in Two(i)) sum = sum * 10 + x; return sum + Two(i)[1]; }
      public static uint Viewed(int i) { ReadOnlySpan<uint> v = Two(i); return v[i] + (uint)v.Length; }
    }
    """;

  [Test, Category("Slow")]
  public void AnArrayACallHasJustGiven_IsWorkedWith([Values] CppStandard standard) {
    var source = Check(Fresh, standard);
    Assert.That(source, Does.Contain("static std::array<std::uint8_t, 4> four(").And.Match(@"static std::(array<std::uint32_t, 2>|vector<std::uint32_t>|shared_ptr<std::vector<std::uint32_t>>) two\("));
  }

  /// <summary>Test design of #4041, 5: an array with two names of which one is written stays shared.</summary>
  [Test, Category("Slow")]
  public void AnArrayWithTwoNames_StaysShared() {
    var source = Check("""
      public static class Names {
        private static int[] Same(int[] a) { a[0]++; return a; }
        public static int F(int i) { var a = new int[] { i, 1 }; var b = Same(a); b[1] += 4; return a[0] * 10 + a[1]; }
      }
      """, CppStandard.Cpp20);
    Assert.That(source, Does.Not.Contain("std::array<").And.Contain("std::shared_ptr<std::vector<std::int32_t>>"));
  }

  /// <summary>Test design of #4041, 8: what a function gets from others takes room in its frame, and what has none there has none anywhere.</summary>
  [TestCase(3096, 125, true, true)]
  [TestCase(3097, 125, true, false)]
  [TestCase(4096, 1, true, false)]
  [TestCase(4097, 512, false, true)]
  [TestCase(4097, 513, false, false)]
  public void TheResultsAFunctionGets_TakeAtMostOnePage(int bytes, int reals, bool isBigInFrame, bool areRealsInFrame) {
    var source = Source(ImportCSharp(Results.Replace("@A", $"{bytes}").Replace("@B", $"{reals}")), CppProfile.Cpp20);
    Assert.Multiple(() => {
      Assert.That(Regex.Count(source, $@"std::array<std::uint8_t, {bytes}>"), Is.EqualTo(isBigInFrame ? 4 : 0), source);
      Assert.That(Regex.Count(source, $@"std::array<double, {reals}>"), Is.EqualTo(areRealsInFrame ? 3 : 0), source);
    });
  }

  [Test, Category("Slow")]
  public void AnArrayThatNeverLeavesItsFunction_IsInTheFrame([Values] CppStandard standard) {
    var source = Check(InFrame, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("  std::array<std::uint32_t, 8> w{};\n"));
      Assert.That(source, Does.Contain("  std::array<std::uint32_t, 3> t = {w[1], w[7], w[3]};\n"));
      Assert.That(source, Does.Contain("  std::array<bool, 4> a{};\n").And.Contain("  std::array<Kind, 3> a{};\n").And.Contain("  std::array<std::int32_t, 1> a{};\n"));
      Assert.That(source, Does.Not.Contain("ply_sa"), "a stackalloc has its name (#5029)");
      Assert.That(source, Does.Contain("ply_at(a, 2)"), "an index outside keeps its test");
      Assert.That(Vectors(source), Is.Empty);
    });
  }

  [Test, Category("Slow")]
  public void AnArrayWithAnotherUse_StaysOnTheHeap([Values] CppStandard standard) {
    var source = Check(OnHeap, standard);
    Assert.That(source, Does.Not.Contain("std::array<"));
  }

  /// <summary>A function value runs one of those the module makes: no reason to keep an array on the heap unless that one comes back (#4352).</summary>
  [TestCase("Lambda", true)]
  [TestCase("Method", true)]
  [TestCase("Bound", true)]
  [TestCase("LambdaBack", false)]
  [TestCase("MethodBack", false)]
  [TestCase("BoundBack", false)]
  [TestCase("Own", false)]
  [TestCase("Given", false)]
  [TestCase("Steps", false)]
  [Category("Slow")]
  public void ACallOfAFunctionValue_IsNoCallOfTheFunction(string name, bool isInFrame) {
    const string body = "{ var a = new int[7]; a[1] = i; return {0} + a[1]; }";
    var function = name switch {
      "Lambda" => "static Func<int, int> Make() => x => x * 3; public static int F(int i) " + body.Replace("{0}", "Make()(i)"),
      "Method" => "static int Three(int x) => x * 3; static Func<int, int> Make() => Three; public static int F(int i) " + body.Replace("{0}", "Make()(i)"),
      "Bound" => "static Func<int, int> Make() => new Times(3).Of; public static int F(int i) " + body.Replace("{0}", "Make()(i)"),
      "LambdaBack" => "static Func<int, int> Make() => x => x > 3 ? F(x - 3) : x; public static int F(int i) " + body.Replace("{0}", "Make()(i)"),
      "MethodBack" => "static int Less(int x) => x > 3 ? F(x - 3) : x; static Func<int, int> Make() => Less; public static int F(int i) " + body.Replace("{0}", "Make()(i)"),
      "BoundBack" => "static Func<int, int> Make() => new Times(3).Back; public static int F(int i) " + body.Replace("{0}", "Make()(i)"),
      "Own" => "public static int F(int i) { Func<int, int> g = x => x + 1; var a = new int[7]; a[1] = i; return g(i) + a[1]; }",
      "Given" => "public static int G(Func<int, int> g, int i) " + body.Replace("{0}", "g(i)") + " static int Three(int x) => x * 3; public static int F(int i) => G(Three, i);",
      _ => "static IEnumerable<int> Up(int n) { for (var k = 0; k < n; ++k) yield return k; } public static int F(int i) { var a = new int[7]; a[1] = i; foreach (var x in Up(i)) a[0] += x; return a[0] + a[1]; }"
    };
    var source = Source(ImportCSharp("using System; using System.Collections.Generic; public sealed class Times { private readonly int _k; public Times(int k) { _k = k; } public int Of(int x) => x * _k; public int Back(int x) => x > 3 ? Values.F(x - _k) : x; } public static class Values { " + function + " }"), CppProfile.Cpp20);
    Assert.That(source.Contains("std::array<std::int32_t, 7> a{}", StringComparison.Ordinal), Is.EqualTo(isInFrame), source);
  }

  /// <summary>Test design of #4425, 1, 4 and 6: functions that call themselves, whose arrays are no larger than a vector.</summary>
  private const string Descending = """
    using System;
    public static class Descents {
      private static byte[] Split(uint x) { byte[] r = { (byte)x, (byte)(x >> 8), 3 }; return r; }
      private static uint Sum(uint[] a) => a[0] + a[1] * 3u + a[5];
      public static uint Own(int i) { var a = new uint[6]; a[1] = (uint)i + 7u; if (i > 0) a[5] = Own(i - 1); return Sum(a); }
      public static int Given(int i) { var b = Split((uint)i * 99u); return i > 0 ? Given(i - 1) * 3 + b[0] - b[1] : b[2]; }
      public static int Beside(int i) => Split((uint)i + 300u)[1];
      public static long There(int i) { long[] a = { i, 4, 5 }; return i > 0 ? Back(i) + a[1] : a[2]; }
      private static long Back(int i) => There(i - 3) * 2;
      public static int Outside(int i) { var a = new int[6]; a[1] = 4; return i > 8 ? Outside(i - 9) : a[i]; }
      public static int Both(int i) { var a = new short[4]; var b = new float[7]; a[1] = (short)i; b[1] = i * 0.5f; return i > 0 ? Both(i - 1) + a[1] + (int)b[1] : 1; }
    }
    """;

  [Test, Category("Slow")]
  public void ASmallArrayOfAFunctionThatCallsItself_IsInTheFrame([Values] CppStandard standard) {
    var source = Check(Descending, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("static std::array<std::uint8_t, 3> split(std::uint32_t x)"), "one caller that calls itself costs no other one its array");
      Assert.That(source, Does.Contain("static std::uint32_t sum(const std::array<std::uint32_t, 6>& a)").And.Contain("  std::array<std::uint32_t, 6> a{};\n"));
      Assert.That(source, Does.Contain("  std::array<std::int64_t, 3> a = {").And.Contain("  std::array<std::int32_t, 6> a{};\n"));
      Assert.That(source, Does.Contain("  std::array<std::int16_t, 4> a{};\n"), "the small one of two");
      Assert.That(Vectors(source), Is.EqualTo(new[] { "  std::vector<float> b(7);" }), "the large one of two");
    });
  }

  /// <summary>Test design of #4425, 2, 3 and 5: the size of a vector is the limit, for each kind of memory.</summary>
  [TestCase("var a = new byte[23];", true)]
  [TestCase("var a = new byte[24];", true)]
  [TestCase("var a = new byte[25];", false)]
  [TestCase("var a = new double[3];", true)]
  [TestCase("var a = new double[4];", false)]
  [TestCase("Span<byte> a = stackalloc byte[24];", true)]
  [TestCase("Span<byte> a = stackalloc byte[25];", false)]
  [TestCase("var r = new[] { new int[] { i, 2, 3 }, new int[] { 4, 5, 6 } }; var a = r[1];", true)]
  [TestCase("var r = new[] { new int[] { i, 2, 3, 4 }, new int[] { 4, 5, 6, 7 } }; var a = r[1];", false)]
  [TestCase("var b = new byte[4]; var a = b; b[1] = 9;", false)]
  public void AFunctionThatCallsItself_HasNoFrameLargerThanWithVectors(string array, bool isInFrame) {
    var source = Source(ImportCSharp($"using System; public static class Limits {{ public static int F(int i) {{ {array} a[0] = 1; return i > 0 ? F(i - 1) + (int)a[1] : (int)a[0]; }} }}"), CppProfile.Cpp20);
    Assert.That(source.Contains("std::array<", StringComparison.Ordinal), Is.EqualTo(isInFrame), source);
  }

  /// <summary>Test design of #4435: functions of the module around those legalization copies from the libraries, whose small arrays are in the frame.</summary>
  private const string OfLibrary = """
    using System;
    public static class Angles {
      public static long Cosine(int i) => BitConverter.DoubleToInt64Bits(Math.Cos(i * 100000.0 + 0.5));
      public static long Sine(int i) => BitConverter.DoubleToInt64Bits(Math.Sin(i * 0.4)) ^ BitConverter.DoubleToInt64Bits(Math.Sin(i * -1e300));
      public static long Zeros(int i) => BitConverter.DoubleToInt64Bits(Math.Sin(i > 0 ? 0.0 : -0.0)) ^ BitConverter.DoubleToInt64Bits(Math.Cos(i > 0 ? 0.0 : -0.0));
      public static int Numbers(int i) { var x = i > 0 ? double.PositiveInfinity : double.NaN; return (double.IsNaN(Math.Cos(x)) ? 1 : 0) + (double.IsNaN(Math.Sin(x)) ? 2 : 0) + (double.IsNaN(Math.Pow(x, 2.5)) ? 4 : 0); }
      public static long Power(int i) => BitConverter.DoubleToInt64Bits(Math.Pow(i + 1.5, 3.25)) ^ BitConverter.DoubleToInt64Bits(Math.Pow(i * 0.3 + 2.0, i * -7.7));
    }
    """;

  [Test, Category("Slow")]
  public void AnArrayOfALibraryFunction_IsInTheFrame([Values] CppStandard standard) {
    var source = Check(OfLibrary, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("  std::array<double, 1> reduced{};\n").And.Contain("static std::int32_t float_trig_reduce_large(double x, std::array<double, 1>& reduced)"), "one its callee writes");
      Assert.That(source, Does.Contain("static std::array<std::uint64_t, 4> float_pow_dint_at("), "one a callee gives");
      Assert.That(Vectors(source), Is.Empty);
    });
  }

  /// <summary>Test design of #4435, 4: the array a public function gives is none of the library, and stays one.</summary>
  [Test]
  public void AnArrayOthersSeeBesideALibraryFunction_StaysOnTheHeap()
    => Assert.That(Source(Legalize(ImportCSharp("using System; public static class Angles { public static double[] F(int i) => new[] { Math.Cos(i * 100000.0) }; }"), CppProfile.Cpp20), CppProfile.Cpp20),
      Does.Contain("std::vector<double> f(std::int32_t i)").And.Contain("  std::array<double, 1> reduced{};\n"));

  /// <summary>Test design 5: one page for all arrays of a function, in the order they are declared.</summary>
  [TestCase(1024, 1, "a")]
  [TestCase(1023, 4, "a b")]
  [TestCase(1023, 5, "a")]
  [TestCase(1025, 4096, "b")]
  [TestCase(4096, 4097, "s")]
  [TestCase(4097, 1, "b")]
  public void TheArraysOfAFunction_TakeAtMostOnePage(int first, int second, string inFrame) {
    var source = Source(ImportCSharp(Sizes.Replace("@A", $"{first}").Replace("@B", $"{second}")), CppProfile.Cpp20);
    var found = Regex.Matches(source, @"std::array<std::(\w+), \d+> (\w+)\{\};").Select(match => match.Groups[2].Value is ['p', ..] ? "s" : match.Groups[2].Value).ToHashSet();
    var expected = inFrame.Split(' ').ToHashSet();
    if (first <= CppFrameArrays.MaxFrameBytes)
      expected.Add("s");
    Assert.That(found, Is.EquivalentTo(expected), source);
  }

  /// <summary>Test design 6: of two arrays of one name, the second has no place left, so neither is in the frame.</summary>
  [Test]
  public void ArraysOfOneName_AreAllInTheFrameOrNone() {
    var source = Source(ImportCSharp("""
      public static class Pair {
        public static int F(int i) { var sum = 0; { var a = new int[600]; a[1] = i; sum += a[1]; } { var a = new int[600]; a[2] = i; sum += a[2]; } return sum; }
      }
      """), CppProfile.Cpp20);
    Assert.That(source, Does.Not.Contain("std::array<"));
    Assert.That(Vectors(source), Has.Count.EqualTo(2));
  }

  /// <summary>Test design 3 and 4: lists, as JavaScript's array literals are, and what no C# of the tests writes.</summary>
  [TestCase("list", true)]
  [TestCase("elements", true)]
  [TestCase("each", true)]
  [TestCase("appended", true)]
  [TestCase("part", true)]
  [TestCase("walked", false)]
  [TestCase("grown", false)]
  [TestCase("address", false)]
  [TestCase("bound", false)]
  [TestCase("unused", true)]
  [Category("Slow")]
  public void AList_IsInTheFrameWhereItKeepsItsLength(string use, bool isInFrame) {
    var (array, list) = (IrType.Array(IrType.I32), IrType.List(IrType.I32));
    var (n, a, b, i, x) = (L("n", IrType.I32), L("a", list), L("b", list), L("i", IrType.I32), L("x", IrType.I32));
    var numbers = new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [R(n), I(5), I(6)]);
    IrExpr made = use == "elements" ? new IrCollection(IrCollectionOp.ListOf, list, [R(n), I(5), I(6)]) : new IrCollection(IrCollectionOp.ListFromArray, list, [numbers]);
    var second = new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(a), I(1)]);
    var set = new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(a), I(1), R(n)]));
    var append = new IrFor(Bin(IrBinaryOp.Less, R(i), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(a)])),
      Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(b), new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(a), R(i)])]))),
      Block(new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1)))));
    IrStmt[] rest = use switch {
      "list" or "elements" => [set, new IrReturn(Bin(IrBinaryOp.Add, second, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(a)])))],
      "each" => [new IrForEachCollection(R(a), EnumerationMode.Live, x, null, Block(new IrAssign(n, Bin(IrBinaryOp.Add, R(n), R(x))))), new IrReturn(R(n))],
      "walked" => [new IrForEachCollection(R(a), EnumerationMode.Live, x, null, Block(new IrAssign(n, Bin(IrBinaryOp.Add, R(n), R(x))), new IrAssign(a, made))), new IrReturn(R(n))],
      "appended" or "part" => [
        new IrDeclare(b, new IrCollection(IrCollectionOp.ListNew, list, [])), new IrDeclare(i, I(use == "part" ? 1 : 0)), append,
        new IrReturn(Bin(IrBinaryOp.Add, new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(b), I(1)]), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(b)])))
      ],
      "bound" => [new IrReturn(Bin(IrBinaryOp.Add, second, new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrBind(a, new IrCollection(IrCollectionOp.ListFromArray, list, [numbers])), I(2)])))],
      "grown" => [new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(a), I(4)])), new IrReturn(second)],
      _ => [new IrReturn(R(n))]
    };
    var module = new IrModule("Lists", [Function("f", IrType.I32, [n], [new IrDeclare(a, made), .. rest])]);
    if (use == "address")
      module = ImportCSharp("public static class Lists { public static unsafe int F(int n) { int[] a = { n, 5, 6 }; fixed (int* p = &a[1]) *p += n; return a[1]; } }");

    Assert.That(IrVerifier.Verify(module), Is.Empty);
    module = Legalize(module, CppProfile.Cpp20);
    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("std::array<std::int32_t, 3> a = {", StringComparison.Ordinal), Is.EqualTo(isInFrame), source);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"lists.hpp\"\n#include <iostream>\nint main() { std::cout << lists::f(9); }\n"),
      Is.EqualTo(Convert.ToString(Eval(module, module.Functions[0].Name, 9), CultureInfo.InvariantCulture)));
  }

  /// <summary>The new arrays on the heap.</summary>
  private static List<string> Vectors(string source) => [.. Regex.Matches(source, @"^ +std::vector<.*$", RegexOptions.Multiline).Select(match => match.Value).Where(line => !line.Contains("return", StringComparison.Ordinal))];

  internal static string Source(IrModule module, CppProfile profile) => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Calls every public function of a source with indices around the bounds of its arrays, and gives the C++.</summary>
  internal static string Check(string text, CppStandard standard, string[]? flags = null) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(text), profile);
    var name = Regex.Match(text, @"static class (\w+)").Groups[1].Value.ToLowerInvariant();
    var calls = new StringBuilder();
    var expected = new List<string>();
    foreach (var function in module.Functions.Where(function => function is { IsPublic: true, Parameters: [{ Type.Kind: IrTypeKind.I32 }] } && function.ReturnType.IsNumeric))
      for (var index = -1; index <= 9; ++index) {
        calls.Append(CultureInfo.InvariantCulture, $"  show(\"{function.Name} {index}\", [] {{ return {name}::{Regex.Replace(function.Name, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant()}({index}); }});\n");
        expected.Add($"{function.Name} {index}: {Value(module, function.Name, index)}");
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>
      #include <stdexcept>

      template <typename F>
      void show(const char* name, F call) {
        std::cout << name << ": ";
        try {
          std::cout << +call() << '\n';
        } catch (const std::exception&) {
          std::cout << "trap\n";
        }
      }

      int main() {
      {{calls}}}
      """, flags: flags ?? ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
    return Source(module, profile);
  }

  private static string Value(IrModule module, string function, int index) {
    try {
      return Convert.ToString(Eval(module, function, index), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException) {
      return "trap";
    }
  }

}
