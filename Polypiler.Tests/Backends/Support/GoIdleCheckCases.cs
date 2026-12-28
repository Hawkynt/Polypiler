using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Checks whose answer is known: of a receiver (#3855), of a signed division (#3856), of a checked operation (#3920) and of a part of a view in front
/// of a load (#3857), in C# the C# compiler builds as well, whose results and traps are the expected ones.
/// </summary>
internal static class GoIdleCheckCases {

  /// <summary>Calls on objects that may be missing; the first argument of a call tells whether there is one.</summary>
  public const string Receivers = """
    using System;

    public sealed class Reader {
      public int At;
      public Reader Next;
      public Reader(int at) { this.At = at; }
      public int Skip(int n) { if (n == 0) return -1; this.At += n; return this.At; }
      public int Read(int n) { this.At += n; return this.At; }
      public bool Bit() => this.Read(1) % 2 != 0;
      public int Two(int n) { var first = this.Read(n); return first * 100 + this.Read(n); }
      public int Sum(int n) { var sum = 0; while (this.Bit()) sum += n; return sum; }
      public int Circle(int n) => n == 0 ? 0 : this.Round(n - 1);
      public int Round(int n) => this.Circle(n);
      public Reader Self() => this;
    }

    public static class Receivers {
      private static int _log;
      private static int Log(int x) { _log = _log * 10 + x; return x; }
      private static Reader Make(bool some) { if (some) return new Reader(4); return null; }
      private static void Clear(ref Reader r) => r = null;
      private static int Logged(Func<int> run) { _log = 0; try { return run() * 1000 + _log; } catch (NullReferenceException) { return -_log; } }

      private static int TwiceOf(Reader r, int n) { r.Skip(0); return r.Skip(n); }
      public static int Twice(bool some, int n) => TwiceOf(Make(some), n);
      private static int BitOf(Reader r) => r.Bit() ? 1 : 2;
      public static int Bit(bool some) => BitOf(Make(some));
      private static int TwoOf(Reader r, int n) => r.Two(n);
      public static int Two(bool some, int n) => TwoOf(Make(some), n);
      private static int SumOf(Reader r, int n) => r.Sum(n);
      public static int Sum(bool some, int n) => SumOf(Make(some), n);
      private static int CircleOf(Reader r, int n) => r.Circle(n);
      public static int Circle(bool some, int n) => CircleOf(Make(some), n);
      private static int UnreadOf(Reader r) { var y = r.At; return r.Skip(0); }
      public static int Unread(bool some) => UnreadOf(Make(some));
      private static int StoredOf(Reader r, int n) { r.At = n; return r.Skip(0) + r.Skip(n); }
      public static int Stored(bool some, int n) => StoredOf(Make(some), n);
      private static int TestedOf(Reader r) { if (r == null) return 77; return r.Skip(0); }
      public static int Tested(bool some) => TestedOf(Make(some));
      private static int InsideOf(Reader r) => r != null && r.Skip(0) < 0 ? 1 : 2;
      public static int Inside(bool some) => InsideOf(Make(some));
      private static int WrittenOf(Reader r, bool again) { r.Skip(0); r = Make(again); return r.Skip(0); }
      public static int Written(bool some, bool again) => WrittenOf(Make(some), again);
      private static int BranchOf(Reader r, bool first) { if (first) r.Skip(1); return r.Skip(0); }
      public static int Branch(bool some, bool first) => BranchOf(Make(some), first);
      private static int LoopOf(Reader r, int n) { var s = 0; for (var i = 0; i < n; ++i) { s += r.Skip(0); r = r.Next; } return s; }
      public static int Loop(bool some, int n) => LoopOf(Make(some), n);
      private static int ByRefOf(Reader r) { r.Skip(1); Clear(ref r); return r.Skip(0); }
      public static int ByRef(bool some) => ByRefOf(Make(some));
      private static int CapturedOf(Reader r) { Action drop = () => r = null; r.Skip(1); drop(); return r.Skip(0); }
      public static int Captured(bool some) => CapturedOf(Make(some));
      private static int FieldOf(Reader r) { r.Next = new Reader(1); r.Next.Skip(1); r.Next = null; return r.Next.Skip(0); }
      public static int Field(bool some) => FieldOf(Make(some));
      private static int CopyOf(Reader r) { r.Skip(1); var q = r; return q.Skip(0) + q.Self().At; }
      public static int Copy(bool some) => CopyOf(Make(some));
      private static int OrderOf(Reader r) => r.Skip(Log(1)) + r.Skip(Log(2)) * r.Read(Log(3));
      public static int Order(bool some) => Logged(() => OrderOf(Make(some)));
      private static int OnlyArgumentOf(Reader r) => r.Bit() ? Log(1) : Log(2);
      public static int OnlyArgument(bool some) => Logged(() => OnlyArgumentOf(Make(some)));
      private static int CaughtOf(Reader r) { try { r.Skip(1); } catch (NullReferenceException) { return Log(5); } return r.Skip(0); }
      public static int Caught(bool some) => Logged(() => CaughtOf(Make(some)));
      private static int AfterTryOf(Reader r) { try { Log(1); r.Skip(1); } catch (NullReferenceException) { Log(2); } return r.Skip(0); }
      public static int AfterTry(bool some) => Logged(() => AfterTryOf(Make(some)));
    }
    """;

  private static readonly bool[] _either = [true, false];

  /// <summary>The calls of <see cref="Receivers"/>.</summary>
  public static IEnumerable<PrototypeCall> ReceiverCalls { get; } = [
    .. from method in new[] { "Bit", "Unread", "Tested", "Inside", "ByRef", "Captured", "Field", "Copy", "OnlyArgument", "Caught", "AfterTry" } from some in _either select new PrototypeCall(method, [some]),
    // Of a missing object .NET evaluates the arguments first, the IR traps in front of them (docs/reference/classes.md, "Known differences").
    new("Order", [true]),
    .. from method in new[] { "Twice", "Two", "Sum", "Circle", "Stored", "Loop" } from some in _either from n in new[] { 0, 1, 2 } select new PrototypeCall(method, [some, n]),
    .. from method in new[] { "Written", "Branch" } from some in _either from other in _either select new PrototypeCall(method, [some, other])
  ];

  /// <summary>Divisions whose numbers may be the smallest value, -1 or 0, or are known not to be.</summary>
  public const string Divisions = """
    using System;

    public static class Divisions {
      private static int _log;
      private static int Log(int x) { _log = _log * 10 + x; return x; }
      public static int Constant(int x) => 8 / x;
      public static int ConstantLeft(int x) => 21 % x;
      public static int Smallest(int x) => int.MinValue / x;
      public static int SmallestLeft(int x) => int.MinValue % x;
      public static int Next(int x) => -2147483647 / x;
      public static long Long(long x) => 1000000007L / x;
      public static long LongSmallest(long x) => long.MinValue / x;
      public static int Any(int x, int y) => x / y;
      public static int AnyLeft(int x, int y) => x % y;
      public static int Positive(int x, int y) { if (y <= 0) return 0; return x / y + x % y; }
      public static int NotNegative(int x, int y) { if (y < 0) return 0; return x / y; }
      public static int FromMinusOne(int x, int y) { if (y < -1) return 0; return x / y; }
      public static int BelowMinusOne(int x, int y) { if (y >= -1) return 0; return x / y; }
      public static int Dividend(int x, int y) { if (x < 0) return 0; return x / y; }
      public static int Captured(int x, int y) { Action drop = () => y = -1; if (y <= 0) return 0; drop(); return x / y; }
      public static int Length(int[] a, int x) => x % a.Length;
      public static int Compound(int x, int y) { if (y <= 0) return x; x /= y; x %= y; return x; }
      public static int Loop(int[] a, int n) { var s = 0; for (var i = 0; i < 9; ++i) s = s * 3 + a[i % a.Length] + i / n; return s; }
      public static int Order(int x, int[] a) { _log = 0; try { return 8 / x + Log(3) + a[0]; } catch (Exception) { return -_log - 1; } }
      public static int OrderOfTwo(int x, int y) { _log = 0; try { return Log(1) + 8 / x + Log(2) + 9 / y; } catch (Exception) { return -_log - 1; } }
      public static int OrderOfTraps(int[] a, int x) { try { return a[4] + 8 / x; } catch (DivideByZeroException) { return -1; } catch (IndexOutOfRangeException) { return -2; } }
      public static int OrderOfTrapsTurned(int[] a, int x) { try { return 8 / x + a[4]; } catch (DivideByZeroException) { return -1; } catch (IndexOutOfRangeException) { return -2; } }
      public static bool Behind(int x) => x != 0 && 8 / x > 2;
      public static int Unused(int x) { var y = 8 / x; return 5; }
    }
    """;

  private static readonly int[] _numbers = [int.MinValue, int.MinValue + 1, -7, -2, -1, 0, 1, 2, 3, 100, int.MaxValue];

  private static readonly int[][] _arrays = [[], [5], [5, 7, 11], [1, 2, 3, 4, 5]];

  /// <summary>The calls of <see cref="Divisions"/>.</summary>
  public static IEnumerable<PrototypeCall> DivisionCalls { get; } = [
    .. from method in new[] { "Constant", "ConstantLeft", "Smallest", "SmallestLeft", "Next", "Behind", "Unused" } from x in _numbers select new PrototypeCall(method, [x]),
    .. from method in new[] { "Long", "LongSmallest" } from x in new[] { long.MinValue, -2, -1, 0, 1, 3, long.MaxValue } select new PrototypeCall(method, [x]),
    .. from method in new[] { "Any", "AnyLeft", "Positive", "NotNegative", "FromMinusOne", "BelowMinusOne", "Dividend", "Compound", "OrderOfTwo", "Captured" } from x in _numbers from y in _numbers select new PrototypeCall(method, [x, y]),
    .. from method in new[] { "Length", "Loop", "OrderOfTraps", "OrderOfTrapsTurned" } from a in _arrays from x in new[] { int.MinValue, -1, 0, 1, 4 } select new PrototypeCall(method, [a, x]),
    .. from x in new[] { -1, 0, 3 } from a in _arrays select new PrototypeCall("Order", [x, a])
  ];

  /// <summary>Checked operations whose numbers may leave their type, or are known not to.</summary>
  public const string Checked = """
    using System;
    using System.Collections.Generic;

    public static class Checked {
      private static int _log;
      private static int Log(int x) { _log = _log * 10 + x; return x; }
      public static int Sum(int x) { if (x > 2147483635) return 0; return checked(x + 12); }
      public static int SumOver(int x) { if (x > 2147483636) return 0; return checked(x + 12); }
      public static int Difference(int x) { if (x < -2147483636) return 0; return checked(x - 12); }
      public static int DifferenceOver(int x) { if (x < -2147483637) return 0; return checked(x - 12); }
      public static int Product(int x) { if (x < -536870912 || x > 536870911) return 0; return checked(x * 4); }
      public static int ProductOver(int x) { if (x < -536870912 || x > 536870912) return 0; return checked(x * 4); }
      public static int Negation(int x) { if (x == int.MinValue) return 0; return checked(-x); }
      public static int NegationFrom(int x) { if (x < -2147483647) return 0; return checked(-x); }
      public static int NegationAny(int x) => checked(-x);
      public static byte Byte(int x) { if (x < 0 || x > 255) return 7; return checked((byte)x); }
      public static byte ByteOver(int x) { if (x < 0 || x > 256) return 7; return checked((byte)x); }
      public static uint Unsigned(int x) { if (x < 0) return 7; return checked((uint)x); }
      public static uint UnsignedUnder(int x) { if (x < -1) return 7; return checked((uint)x); }
      public static int Narrow(long x) { if (x < int.MinValue || x > int.MaxValue) return 7; return checked((int)x); }
      public static int NarrowOver(long x) { if (x < int.MinValue || x > 2147483648) return 7; return checked((int)x); }
      public static long Long(long x) { if (x < -1000000 || x > 1000000) return 7; return checked(x * x * 3 - x); }
      public static ulong Huge(ulong x) => checked(x * x);
      public static int Closure(int x) { Action raise = () => x = int.MaxValue; if (x > 5) return 0; raise(); return checked(x + 12); }
      public static int Loop(int[] a) { var s = 0; for (var i = 0; i < 20; ++i) s = checked(s + a[checked((int)((long)i * 3 % 4))] + checked(i * 4 + 1)); return s; }
      public static int[] Stretch(int[] a) { for (var i = 0; i < 4; ++i) a[checked((int)((long)i + 4))] = a[checked((int)((long)i + 4))] ^ a[i]; return a; }
      public static int[] Store(int[] a, long n) { a[checked((int)n)] = a[1] + 1; return a; }
      public static int StoreLogged(int[] a, long n) { _log = 0; try { a[checked((int)n)] = Log(3); return _log; } catch (Exception) { return -_log - 1; } }
      public static int List(int[] a, long n) { var l = new List<int>(a); _log = 0; try { l[checked((int)n)] = l[1] + 1; return l[0] * 100 + l[1]; } catch (Exception) { return -1; } }
      public static int Order(int x) { _log = 0; if (x > 9) return 0; try { return checked(x + 12) + Log(3) + checked(x - 2147483647); } catch (Exception) { return -_log - 1; } }
    }
    """;

  private static readonly int[] _edges = [int.MinValue, int.MinValue + 1, -2147483637, -2147483636, -536870913, -536870912, -1, 0, 1, 5, 9, 10, 255, 256, 257, 536870911, 536870912, 2147483635, 2147483636, 2147483637, int.MaxValue];

  /// <summary>The calls of <see cref="Checked"/>.</summary>
  public static IEnumerable<PrototypeCall> CheckedCalls { get; } = [
    .. from method in new[] { "Sum", "SumOver", "Difference", "DifferenceOver", "Product", "ProductOver", "Negation", "NegationFrom", "NegationAny", "Byte", "ByteOver", "Unsigned", "UnsignedUnder", "Closure", "Order" } from x in _edges select new PrototypeCall(method, [x]),
    .. from method in new[] { "Narrow", "NarrowOver", "Long" } from x in new[] { long.MinValue, -2147483649, -2147483648, -1000001, -1000000, 0, 1000000, 1000001, 2147483647, 2147483648, 2147483649, long.MaxValue } select new PrototypeCall(method, [x]),
    .. from x in new ulong[] { 0, 4294967295, 4294967296, ulong.MaxValue } select new PrototypeCall("Huge", [x]),
    .. from method in new[] { "Loop", "Stretch" } from a in new[] { new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, [int.MaxValue, 1, 1, 1, 1, 1, 1, 1] } select new PrototypeCall(method, [a]),
    .. from n in new[] { 0L, 1, 2 } select new PrototypeCall("Store", [new[] { 5, 7, 9 }, n]),
    .. from method in new[] { "StoreLogged", "List" } from n in new[] { long.MinValue, -1, 0, 1, 2, 3, 2147483648, 4294967296, long.MaxValue } select new PrototypeCall(method, [new[] { 5, 7, 9 }, n])
  ];

  /// <summary>Numbers read from and written to parts of views.</summary>
  public const string Parts = """
    using System;
    using System.Buffers.Binary;

    public static class Parts {
      private static int _log;
      private static uint Log(uint x) { _log = 1; return x; }
      private static ushort Read16(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt16BigEndian(h.Slice(i));
      private static uint Read32(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(i));
      private static ulong Read64(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt64LittleEndian(h.Slice(i, 8));
      private static uint Exact(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(i, 4));
      private static uint Longer(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(i, 5));
      private static uint Shorter(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(i, 3));
      private static uint Twice(ReadOnlySpan<byte> h, int i) => BinaryPrimitives.ReadUInt32BigEndian(h.Slice(2).Slice(i));
      private static uint Fixed(ReadOnlySpan<byte> h) => BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(5));
      private static void Write(Span<byte> h, int i, uint x) => BinaryPrimitives.WriteUInt32LittleEndian(h.Slice(i), x);
      private static void WriteExact(Span<byte> h, int i, uint x) => BinaryPrimitives.WriteUInt16BigEndian(h.Slice(i, 2), (ushort)x);
      private static void WriteLogged(Span<byte> h, int i) => BinaryPrimitives.WriteUInt32LittleEndian(h.Slice(i), Log(9));
      public static ushort Of16(byte[] d, int i) => Read16(d, i);
      public static uint Of32(byte[] d, int i) => Read32(d, i);
      public static ulong Of64(byte[] d, int i) => Read64(d, i);
      public static uint OfExact(byte[] d, int i) => Exact(d, i);
      public static uint OfLonger(byte[] d, int i) => Longer(d, i);
      public static uint OfShorter(byte[] d, int i) => Shorter(d, i);
      public static uint OfTwice(byte[] d, int i) => Twice(d, i);
      public static uint OfFixed(byte[] d) => Fixed(d);
      public static uint OfArray(byte[] d, int i) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(i, 4));
      public static byte[] Stored(byte[] d, int i) { Write(d, i, 0xDEADBEEF); return d; }
      public static byte[] StoredExact(byte[] d, int i) { WriteExact(d, i, 0xBEEF); return d; }
      public static int Logged(byte[] d, int i) { _log = 0; try { WriteLogged(d, i); return _log; } catch (Exception) { return _log - 5; } }
    }
    """;

  private static byte[] Bytes(int count) => [.. Enumerable.Range(1, count).Select(value => (byte)(value * 37))];

  /// <summary>The calls of <see cref="Parts"/>.</summary>
  public static IEnumerable<PrototypeCall> PartCalls { get; } = [
    .. from method in new[] { "Of16", "Of32", "Of64", "OfExact", "OfLonger", "OfShorter", "OfTwice", "Stored", "StoredExact", "Logged" }
      from count in new[] { 0, 9 } from i in new[] { int.MinValue, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, int.MaxValue } select new PrototypeCall(method, [Bytes(count), i]),
    // Outside, a part of an array is an element outside it, whose trap has another name (#3081).
    .. from i in Enumerable.Range(0, 6) select new PrototypeCall("OfArray", [Bytes(9), i]),
    .. from count in new[] { 0, 5, 8, 9 } select new PrototypeCall("OfFixed", [Bytes(count)])
  ];

}
