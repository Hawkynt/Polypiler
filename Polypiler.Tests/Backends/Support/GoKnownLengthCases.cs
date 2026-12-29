using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Tests of the length of an array whose answer is known, and of some whose answer only looks known, for the Go backend
/// (#3923): arrays made in the function, read or tested in front, passed to methods nothing else calls, written in between.
/// </summary>
internal static class GoKnownLengthCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;
    public static class Lengths {
      private static readonly byte[] Table = { 3, 1, 4, 1, 5 };
      private const int Size = 16;
      private static int Put(byte[] a, int i, int v) { if ((uint)i < (uint)a.Length) a[i] = (byte)v; return a.Length; }
      private static int Sum(byte[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) s = s * 3 + a[i]; return s; }
      public static int Made(int n) { var a = new byte[Size]; for (var i = 0; i < Size; ++i) if (a.Length > i) a[i] = (byte)(i * n); return Sum(a); }
      public static int Past(int n) { var a = new byte[Size]; for (var i = -1; i <= Size; ++i) if (i >= 0 && a.Length > i) a[i] = (byte)(i + n); return Sum(a); }
      public static int Variable(int n) { var a = new int[n]; var s = 0; for (var i = 0; i < n; ++i) { if (i < a.Length) a[i] = i * i; s += a[i]; } return s; }
      public static int Moved(int n) { var m = n; var a = new int[m]; m += 2; var s = 0; for (var i = 0; i < m; ++i) if (i < a.Length) { a[i] = i + 1; s += a[i]; } return s; }
      public static int Edges(int k) { var a = new byte[k == 0 ? 0 : 1]; if (a.Length > 0) a[0] = 7; if (a.Length > 1) a[1] = 8; return a.Length > 0 ? a[0] : -1; }
      public static int Written(int k) { var a = new[] { 5, 6, 7 }; return (a.Length > 2 ? a[2] : 0) * 10 + (a.Length > 3 ? a[3] : 1) + (a.Length == 3 ? k : -k); }
      public static int Read(byte[] a) { var x = a[5]; if (a.Length > 5) x += 1; if (a.Length > 3) x += a[3]; if (a.Length > 6) x += a[6]; return x; }
      public static int Stored(byte[] a) { a[2] = 9; if (a.Length > 2) a[1] = 4; if (a.Length > 3) a[3] = 1; return Sum(a); }
      public static int Index(byte[] a, int i) { var x = a[i]; if (i < a.Length) x += 1; i++; if (i < a.Length) x += a[i]; return x; }
      public static int Maybe(byte[] a, int i) { var x = i > 2 && a[i] > 3 ? 1 : 0; if (a.Length > 3) x += 10; return x; }
      public static int Guarded(byte[] a) { if (a.Length != 4) return -a.Length; var s = 0; for (var i = 0; i < 4; ++i) if (i < a.Length) s += a[i]; return a.Length > 4 ? 99 : s; }
      public static int Null(int k) { byte[] a = null; if (k > 0) a = new byte[4]; if (a.Length > 3) return a.Length; return -1; }
      public static int NullPassed(int k) { return Longest(k > 0 ? new byte[4] : null); }
      private static int Longest(byte[] a) { return a.Length > 3 ? 4 : a.Length; }
      public static int Again(int k) { var a = new byte[8]; if (k > 1) a = new byte[k]; if (a.Length > 7) a[7] = 1; return a.Length > 2 ? a[2] + a.Length : a.Length; }
      public static int Loop(int n) { var a = new byte[8]; var s = 0; for (var i = 0; i < n; ++i) { if (a.Length > 7) s += a[7] + 1; a = new byte[a.Length - 1]; } return s * 10 + a.Length; }
      public static int Swap(int k) { var a = new byte[2]; var b = new byte[5]; for (var i = 0; i < k; ++i) { var t = a; a = b; b = t; } return (a.Length > 2 ? 100 : 0) + (b.Length > 2 ? 10 : 0); }
      private static void Mix(byte[] s) { var t = s[1]; if (s.Length > 5) s[1] = s[5]; if (s.Length > 5) s[5] = t; if (s.Length > 15) s[15] ^= 3; if (s.Length > 16) s[16] = 1; }
      public static int Rounds(int n) { var s = new byte[Size]; for (var i = 0; i < Size; ++i) s[i] = (byte)(i * 7); for (var r = 0; r < n; ++r) Mix(s); return Sum(s); }
      private static int Two(byte[] a) { return (a.Length > 3 ? a[3] : 50) + (a.Length > 7 ? 1000 : 0) + (a.Length > 8 ? 2000 : 0); }
      public static int Several(int k) { return k > 0 ? Two(new byte[] { 1, 2, 3, 4 }) : Two(new byte[8]); }
      private static int Outer(byte[] a) { return Inner(a) + (a.Length == 6 ? 1 : 0); }
      private static int Inner(byte[] a) { return a.Length == 6 ? 40 : 0; }
      public static int Levels(int k) { return Outer(new byte[6]) + k; }
      private static int Shorter(byte[] a) { if (a.Length > 3) return Shorter(new byte[a.Length - 1]) + 1; return a.Length * 10; }
      public static int Recursive(int k) { return Shorter(new byte[8]) + k; }
      private static byte[] Four(int k) { if (k > 3) return new byte[] { 9, 9, 9, 9 }; var r = new byte[4]; r[0] = (byte)k; return r; }
      private static byte[] Open(int k) { return k > 3 ? new byte[3] : new byte[4]; }
      public static int Given(int k) { var a = Four(k); var b = Open(k); return (a.Length > 3 ? a[3] : -5) + (b.Length > 3 ? 100 : 200) + a[0]; }
      public static int Global(int i) { var s = 0; for (var j = 0; j < 5; ++j) if (j < Table.Length) s += Table[j]; return i >= 0 && i < Table.Length ? s + Table[i] : s; }
      public static int Closure(int k) { var a = new byte[6]; Func<int> f = () => { a = new byte[k]; return a.Length; }; var n = f(); return a.Length > 3 ? n + 100 : n; }
      private static int Asked(byte[] a) { return a.Length > 3 ? 1 : 0; }
      public static int Inside(int k) { Func<int> f = () => Asked(new byte[k]); return f() * 10 + Asked(new byte[4]); }
      public static int Valued(int k) { Func<byte[], int> f = Asked; return f(new byte[k]); }
      private static void Cut(ref byte[] a) { a = new byte[1]; }
      public static int Reference(int k) { var a = new byte[5]; if (k > 0) Cut(ref a); return a.Length > 4 ? 5 : a.Length; }
      public static int Tried(int k) { var a = new byte[5]; try { if (k > 0) a = new byte[2]; a[3] = 1; } catch (IndexOutOfRangeException) { return a.Length > 3 ? 1 : -a.Length; } return a.Length > 3 ? 2 : 3; }
      public static int Elements(int k) { var all = new[] { new byte[2], new byte[k] }; var s = 0; foreach (var a in all) s = s * 10 + (a.Length > 2 ? 1 : 2); return s; }
      public static int While(int n) { var a = new byte[4]; var i = 0; while (i < a.Length && i < n) { if (i < a.Length) a[i] = 2; ++i; } return Sum(a) * 10 + (i < a.Length ? 1 : 0); }
      public static int Negative(int n) { var a = new byte[n]; return a.Length > n ? 1 : a.Length >= 0 ? 2 : 3; }
      public static int Index32(int i) { var a = new byte[Size]; return Put(a, i, 5) + Sum(a); }
    }
    """;

  /// <summary>
  /// The same for arrays and lists in fields, for lists in variables and for tests of <c>null</c> (#3927): fields and lists
  /// written by the statement, by another object, by calls, in branches, loops and <c>try</c>.
  /// </summary>
  public const string Fields = """
    using System;
    using System.Collections.Generic;
    public class Box {
      public uint[] K; public byte[] B; public List<int> L; public int N;
      public Box(int n) { this.K = new uint[4]; if (this.K.Length > 0) this.K[0] = 1; if (this.K.Length > 3) this.K[3] = (uint)n; if (this.K.Length > 4) this.K[4] = 9; this.N = this.K.Length; }
      public virtual void Turn(int n) { if (n > 2) this.K = new uint[2]; }
      public void Far(int n) { this.Near(n); }
      private void Near(int n) { if (n > 2) this.K = new uint[1]; else this.N += 1; }
      public void Grow(int n) { for (var i = 0; i < n; ++i) this.L.Add(i); }
      public void Quiet() { this.N += 7; }
      public void Fail(int n) { this.K = new uint[1]; if (n > 1) throw new InvalidOperationException("no"); this.K = new uint[8]; }
      public int Own(int n) { this.K = new uint[4]; this.Turn(n); return this.K.Length > 3 ? 1 : 2; }
      public int Both(int n) { this.K = new uint[4]; this.Quiet(); return this.K.Length > 3 ? this.N : 2; }
      public int Loop(int n) { this.K = new uint[4]; var s = 0; for (var i = 0; i < n; ++i) { if (this.K.Length > 3) s += 1; if (i == 2) this.K = new uint[3]; } return s; }
      public int Items() { var s = 0; for (var i = 0; i < this.L.Count; ++i) { if ((uint)i < (uint)this.L.Count) s = s * 3 + this.L[i]; this.L[i] = s; } return s; }
      public int Eaten() { var s = 0; for (var i = 0; i < this.L.Count; ++i) { this.L.RemoveAt(0); if (i < this.L.Count) s = s * 3 + this.L[i] + 1; } return s; }
    }
    public sealed class Other : Box {
      public Other(int n) : base(n) { this.N += this.K.Length > 3 ? 100 : 200; }
      public override void Turn(int n) { if (n > 1) this.K = new uint[3]; }
    }
    public static class Places {
      public static int Made(int n) { var b = new Box(n); return (b.K.Length > 3 ? (int)b.K[3] : -1) + b.N * 100; }
      public static int Derived(int n) { var b = new Other(n); return b.N + b.Own(n); }
      public static int Virtual(int n) { Box b = new Box(n); if (n > 0) b = new Other(n); return b.Own(n); }
      public static int Same(int n) { var b = new Box(n); b.Own(n); return b.Both(n) * 10 + b.Loop(n); }
      public static int Aliased(int n) { var b = new Box(n); var c = n > 1 ? b : new Box(n); b.K = new uint[5]; c.K = new uint[2]; return (b.K.Length > 4 ? 1 : 2) + (c.K.Length > 1 ? 10 : 20); }
      public static int Replaced(int n) { var b = new Box(n); b.K = new uint[5]; if (n > 1) b = new Box(n); return b.K.Length > 4 ? 1 : 2; }
      public static int Called(int n) { var b = new Box(n); b.K = new uint[4]; b.Far(n); return b.K.Length > 3 ? 1 : 2; }
      public static int Behind(int n) { var b = new Box(n); b.K = new uint[4]; if (n > 0) b.Far(n); var t = b.K; return t.Length > 3 ? 1 : t.Length; }
      private static int Change(Box b, int n) { b.K = new uint[n]; return n; }
      public static int Inside(int n) { var b = new Box(n); b.K = new uint[4]; return (b.K.Length > 3 && Change(b, n & 7) > 1 && b.K.Length > 3) ? 1 : 2; }
      public static int Condition(int n) { var b = new Box(n); b.K = new uint[4]; if (b.K.Length > 3 && Change(b, n & 7) > 1) return b.K.Length > 3 ? 1 : 2; return b.K.Length > 3 ? 3 : 4; }
      public static int While(int n) { var b = new Box(n); b.K = new uint[4]; var s = 0; while (Change(b, (n & 7) + s) < 6) { s += b.K.Length > 3 ? 2 : 1; } return s * 10 + (b.K.Length > 6 ? 1 : 0); }
      public static int Read(int n) { var b = new Box(n); b.K = new uint[n & 7]; var x = b.K[3]; b.Quiet(); return b.K.Length > 3 ? (int)x + 1 : 5; }
      public static int Null(int n) { var b = new Box(n); b.K = null; if (n > 1) b.K = new uint[4]; return b.K.Length > 3 ? 1 : 2; }
      public static int NoBox(int n) { Box b = null; if (n > 1) b = new Box(n); return b.K.Length > 3 ? 1 : 2; }
      public static int Tried(int n) { var b = new Box(n); b.K = new uint[4]; try { b.Fail(n); if (b.K.Length > 7) return 7; } catch (InvalidOperationException) { return b.K.Length > 3 ? 1 : 2; } return b.K.Length > 3 ? 3 : 4; }
      public static int Closure(int n) { var b = new Box(n); b.K = new uint[4]; Action f = () => b.K = new uint[n & 7]; f(); return b.K.Length > 3 ? 1 : 2; }
      public static int Value(int n) { var b = new Box(n); Action<Box> f = x => x.K = new uint[n & 7]; b.K = new uint[4]; f(b); return b.K.Length > 3 ? 1 : 2; }
      private static void Put(ref uint[] a, int n) { a = new uint[n & 7]; }
      public static int Reference(int n) { var b = new Box(n); b.K = new uint[4]; Put(ref b.K, n); return b.K.Length > 3 ? 1 : 2; }
      public static int Switch(int n) { var b = new Box(n); b.K = new uint[4]; switch (Change(b, n & 7)) { case 1: return b.K.Length > 3 ? 1 : 2; case 5: return b.K.Length > 3 ? 3 : 4; default: return b.K.Length; } }
      public static int Field(int n) { var b = new Box(n); var l = new List<int> { 1, 2, 3 }; b.L = l; if (b.L.Count > 2) b.L[2] = n; if (b.L.Count > 3) b.L[3] = 1; return b.Items(); }
      public static int Shrunk(int n) { var b = new Box(n); var l = new List<int> { 1, 2, 3, 4, 5 }; b.L = l; return b.Eaten(); }
      public static int Grown(int n) { var b = new Box(n); var l = new List<int> { 1, 2, 3 }; b.L = l; b.Grow(n & 7); return (b.L.Count > 3 ? b.L[3] : -1) + (b.L.Count > 2 ? 100 : 200); }
      public static int Cleared(int n) { var l = new List<int> { 1, 2, 3 }; var m = l; if (n > 1) m.Clear(); return l.Count > 2 ? l[2] : -1; }
      public static int Kept(int n) { var l = new List<int> { 1, 2, 3 }; var m = new List<string>(); m.Add("x"); l[1] = n; if (l.Contains(n)) l[0] = 5; return l.Count > 2 ? l[0] + m.Count : -1; }
      public static int Removed(int n) { var l = new List<int> { 1, 2, 3 }; l.RemoveAt(l.Count - 1); return l.Count > 2 ? 1 : l.Count; }
      public static int Inserted(int n) { var l = new List<int>(); if (l.Count > 0) return -1; l.Insert(0, n); return l.Count > 0 ? l[0] : -2; }
      public static int Got(int n) { var l = new List<int>(); for (var i = -4; i < n; ++i) l.Add(i); var x = l[2]; return l.Count > 2 ? x : -1; }
      private static int Asked(List<int> l) { return l.Count > 2 ? l[2] : l.Count; }
      public static int Passed(int n) { var l = new List<int> { 4, 5, 6 }; var m = new List<int> { 4, 5, 6, 7 }; return Asked(l) + Asked(m); }
      private static int Drained(List<int> l) { var c = l.Count > 2 ? 1 : 2; l.Clear(); return l.Count > 2 ? 10 : 20 + c; }
      public static int Twice(int n) { var l = new List<int> { 1, 2, 3 }; return Drained(l) * 100 + Drained(l); }
      private static int Cut(List<int> l) { l.Clear(); return 1; }
      private static int Second(int x, List<int> l) { return l.Count > 2 ? x : -x; }
      public static int Order(int n) { var l = new List<int> { 1, 2, 3 }; return Second(Cut(l), l); }
      public static int NullList(int n) { var b = new Box(n); var l = new List<int> { 1 }; if (n > 1) b.L = l; return b.L.Count > 0 ? 1 : 2; }
      private static int Fed(Box b, byte[] a) { if (a.Length == 0) return -1; for (var i = 0; i < a.Length; ++i) b.L.Add(a[i]); return b.L.Count; }
      public static int Feed(int n) { var b = new Box(n); var l = new List<int> { 1 }; if (n > 1) b.L = l; return Fed(b, new byte[n & 3]); }
      private static int Unfed(Box b, byte[] a) { if (a.Length == 1) return -1; for (var i = 0; i < a.Length; ++i) b.L.Add(a[i]); return 7; }
      public static int Unfeed(int n) { var b = new Box(n); var l = new List<int> { 1 }; if (n > 1) b.L = l; return Unfed(b, new byte[n & 3]); }
      private static int Tested(byte[] a) { if (a is null || a.Length == 0) return -1; if (a.Length > 0) return a[0]; return -2; }
      public static int Nulls(int n) { byte[] a = null; if (n > 1) a = new byte[0]; if (n > 2) a = new byte[] { 5, 6 }; return Tested(a); }
      private static int Late(byte[] a, int n) { if (n > 2 && a is null) return -1; return a.Length > 0 ? 1 : 2; }
      public static int LateNull(int n) { byte[] a = null; if (n > 1 && n < 4) a = new byte[1]; return Late(a, n); }
    }
    """;

  private static readonly byte[][] _arrays = [[], [1], [1, 2, 3], [1, 2, 3, 4], [1, 2, 3, 4, 5, 6], [1, 2, 3, 4, 5, 6, 7]];

  /// <summary>The calls: every method with numbers at the limits, or with arrays shorter and longer than what it asks for.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] {
      "Made", "Past", "Variable", "Moved", "Edges", "Written", "Null", "NullPassed", "Again", "Loop", "Swap", "Rounds", "Several", "Levels", "Recursive", "Given", "Global", "Closure",
      "Inside", "Valued", "Reference", "Tried", "Elements", "While", "Negative", "Index32"
    }.SelectMany(method => new[] { -1, 0, 1, 2, 3, 4, 5, 9, 15, 16 }.Select(number => new PrototypeCall(method, [number]))),
    .. new[] { "Read", "Stored", "Guarded" }.SelectMany(method => _arrays.Select(array => new PrototypeCall(method, [array.ToArray()]))),
    .. new[] { "Index", "Maybe" }.SelectMany(method => _arrays.SelectMany(array => new[] { -1, 0, 2, 3, 5, 6 }.Select(index => new PrototypeCall(method, [array.ToArray(), index]))))
  ];

  /// <summary>The calls of <see cref="Fields"/>.</summary>
  public static IReadOnlyList<PrototypeCall> FieldCalls { get; } = [
    .. new[] {
      "Made", "Derived", "Virtual", "Same", "Aliased", "Replaced", "Called", "Behind", "Inside", "Condition", "While", "Read", "Null", "NoBox", "Tried", "Closure", "Value", "Reference", "Switch",
      "Field", "Shrunk", "Grown", "Cleared", "Kept", "Removed", "Inserted", "Got", "Passed", "Twice", "Order", "NullList", "Feed", "Unfeed", "Nulls", "LateNull"
    }.SelectMany(method => Enumerable.Range(-1, 8).Select(number => new PrototypeCall(method, [number])))
  ];

}
