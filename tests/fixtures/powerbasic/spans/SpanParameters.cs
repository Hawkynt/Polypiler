// Spans in variables (#4574): parameters that are read, written, cut, passed on and given another view,
// and locals that are parts of them. Every method with a span parameter is called with arrays; a method
// XArray calls X with them, which reflection cannot, and is the C# compiler's answer to the same call.
// Written for this repository.
using System;

namespace Polypiler.Fixtures.Prototype;

public abstract class SpanHash {
  public abstract int Run(ReadOnlySpan<byte> data);
  public int Rest(byte[] data) => this.Run(data.AsSpan(1));
}

public sealed class SpanXor : SpanHash {
  private readonly int _seed;
  public SpanXor(ReadOnlySpan<byte> key) { this._seed = key[0]; }
  public override int Run(ReadOnlySpan<byte> data) {
    var x = this._seed;
    foreach (var b in data)
      x ^= b;
    return x;
  }
}

public static class SpanParameters {

  private static readonly int[] Table = { 10, 20, 30, 40 };

  // Whole arrays only: the parameter is the array.
  public static int Sum(ReadOnlySpan<byte> data) { var sum = 0; foreach (var b in data) sum += b; return sum; }
  public static int SumArray(byte[] data) => Sum(data);
  public static int At(ReadOnlySpan<byte> data, int index) => data[index];
  public static int AtArray(byte[] data, int index) => At(data, index);

  // One element type each, read or written.
  public static int Shorts(ReadOnlySpan<short> data) { var sum = 0; foreach (var x in data[1..]) sum += x; return sum; }
  public static int ShortsArray(short[] data) => Shorts(data);
  public static uint Words(ReadOnlySpan<ushort> data, int from) { uint sum = 0; foreach (var x in data.Slice(from)) sum += x; return sum; }
  public static uint WordsArray(ushort[] data, int from) => Words(data, from);
  public static uint DWords(ReadOnlySpan<uint> data) { uint x = 0; for (var i = 0; i < data.Length; i += 2) x ^= data[i]; return x; }
  public static uint DWordsArray(uint[] data) => DWords(data);
  public static void Negate(Span<int> data) { for (var i = 0; i < data.Length; ++i) data[i] = -data[i]; }
  public static void NegateArray(int[] data) => Negate(data);
  public static void Lower(Span<sbyte> data, int at) { data[at]--; data[at] -= 2; }
  public static void LowerArray(sbyte[] data, int at) => Lower(data, at);

  // Adler-32 of a whole array and, for Tail, of a part of one.
  public static uint Adler(ReadOnlySpan<byte> data) {
    uint a = 1, b = 0;
    for (var i = 0; i < data.Length; ++i) {
      a = (a + data[i]) % 65521;
      b = (b + a) % 65521;
    }
    return (b << 16) | a;
  }
  public static uint AdlerArray(byte[] data) => Adler(data);
  public static uint Tail(ReadOnlySpan<byte> data, int from) => Adler(data.Slice(from));
  public static uint TailArray(byte[] data, int from) => Tail(data, from);

  // An index next to a part of an array lies in the array but not in the span.
  public static int InPart(ReadOnlySpan<byte> data, int index) => data[index];
  public static int InPartArray(byte[] data, int index) => InPart(data, index);
  public static int Beside(byte[] data, int start, int length, int index) => InPart(data.AsSpan(start, length), index);

  // A parameter that is cut and cut again.
  public static int Skip(ReadOnlySpan<byte> data) { while (data.Length > 0 && data[0] == 0) data = data.Slice(1); return data.Length * 10 + (data.Length > 0 ? data[0] : 0); }
  public static int SkipArray(byte[] data) => Skip(data);
  public static int Last(ReadOnlySpan<byte> data, int n) { data = data.Slice(data.Length - n); data = data[..(n - 1)]; return data.Length * 1000 + data[data.Length - 1]; }
  public static int LastArray(byte[] data, int n) => Last(data, n);

  // Two parts of one array, compared up to the first difference.
  public static int Match(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) { var i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) ++i; return i; }
  public static int MatchArray(byte[] a, byte[] b) => Match(a, b);
  public static int Halves(ReadOnlySpan<byte> data) => Match(data[..(data.Length / 2)], data[(data.Length / 2)..]);
  public static int HalvesArray(byte[] data) => Halves(data);

  // Stores through a part reach the array, and a store behind it traps before the array changes.
  public static void Put(Span<byte> target, int at, byte value) { target[at] = value; target[at] += 2; }
  public static void PutArray(byte[] target, int at, byte value) => Put(target, at, value);
  public static void PutPart(byte[] target, int start, int length, int at) => Put(target.AsSpan(start, length), at, 7);
  public static byte[] Made(int n) { var made = new byte[n]; Put(made.AsSpan(1, 2), 1, 7); Put(made, 0, 3); return made; }

  // The bounds of a cut whose values are computed, the array read before the second one changes the first.
  private static int _next;
  private static int Next(int step) { _next += step; return _next; }
  public static int Ordered(byte[] data) { _next = 0; return InPart(data.AsSpan(Next(1), Next(2)), Next(-1) - 2) * 100 + _next; }

  // Copies, fills and arrays of a part of a parameter.
  public static byte[] Copy(ReadOnlySpan<byte> data) { var r = new byte[data.Length + 1]; data.CopyTo(r); data[1..].CopyTo(r.AsSpan(2)); return r; }
  public static byte[] CopyArray(byte[] data) => Copy(data);
  public static int Filled(Span<int> data) { var part = data.Slice(1, 2); part.Fill(-3); return part.ToArray().Length + data[1]; }
  public static int FilledArray(int[] data) => Filled(data);

  // Views of more than one array: a choice, another array for a parameter, a local that changes its array.
  public static int Choose(byte[] a, byte[] b, bool first) { ReadOnlySpan<byte> s = first ? a.AsSpan(1) : b; s = s.Slice(1); return s[0] + s.Length * 1000; }
  public static int Other(ReadOnlySpan<byte> data, byte[] other) { var n = data.Length; data = other; return n * 1000 + data[0] + data.Length; }
  public static int OtherArray(byte[] data, byte[] other) => Other(data, other);
  public static int Previous(byte[] data) {
    ReadOnlySpan<byte> before = default;
    var total = 0;
    for (var i = 0; i < data.Length; ++i) {
      var made = new byte[] { data[i], 1 };
      if (before.Length > 0)
        total = total * 10 + before[0];
      before = made;
    }
    return total;
  }

  // stackalloc, a part of it, and a table.
  public static int Stack(int n) { Span<int> t = stackalloc int[n]; for (var i = 0; i < t.Length; ++i) t[i] = i * 2; var u = t[1..]; u[0] = 9; return t[1] * 100 + u.Length + t[n - 1]; }
  public static int Look(int index) { ReadOnlySpan<int> t = Table; return t[index] + t.Slice(1)[0]; }

  // Empty spans and an array that may be null.
  public static int Length(ReadOnlySpan<byte> data) => data.Length;
  public static int LengthArray(byte[] data) => Length(data);
  public static int Empty() { ReadOnlySpan<byte> none = default; return none.Length * 100 + Length(default) * 10 + Length(new byte[] { 1, 2 }); }

  // Spans of a constructor and of a virtual method.
  public static int Virtual(byte[] data) { SpanHash hash = new SpanXor(data.AsSpan(0, 1)); return hash.Rest(data) * 1000 + hash.Run(data); }

}
