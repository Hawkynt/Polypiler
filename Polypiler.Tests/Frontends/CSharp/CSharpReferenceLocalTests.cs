using System;
using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>ref</c> variables that name an element of an array or a span (#4222), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpReferenceLocalTests {

  private static string Source(string body) => $$"""
    using System; using System.Runtime.InteropServices;
    public enum Mark : byte { None, One, Two }
    public struct Pair { public int A; public byte B; }
    public ref struct Cursor(int[] data) { public int[] Data = data; public int At = 1; public void Move() { this.Data = [9, 8, 7, 6]; this.At = 0; } public int Add(int n) { ref var p = ref this.Data[this.At]; this.Move(); p += n; return this.Data[0] * 100 + p; } }
    public sealed class Box { public int[] Data = [1, 2, 3, 4]; public int At = 2; public int Bump(int n) { ref var p = ref this.Data[this.At]; this.At = 0; this.Data = new int[4]; p += n; return p * 10 + this.Data[2]; } }
    public static class Snippet {
      private static readonly int[] Table = [5, 6, 7, 8];
      private static readonly int[] State = new int[4];
      private static int _calls;
      private static int[] Made() { ++_calls; return [1, 2, 3, 4]; }
      private static int Next(int i) { ++_calls; return i; }
      private static void Bump(ref int x) => x += 3;
      private static int Twice(in int x) => x * 2;
      private static void Set(out int x) => x = 6;
      private static int Sum(ReadOnlySpan<int> s) { var r = s.Length; foreach (var x in s) r = r * 31 + x; return r; }
      private static T Largest<T>(T[] a, int n) where T : struct, IComparable<T> { ref var p = ref a[0]; for (var i = 1; i < n; ++i) if (a[i].CompareTo(p) > 0) p = a[i]; return p; }
      public static int F(int n) { _calls = 0; {{body}} }
    }
    """;

  private static string AgreesWithDotNet(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 1 and 2: each use, with an index before, inside and behind the array.</summary>
  [TestCase("var t = Made(); ref var p = ref t[n]; return p;")]
  [TestCase("var t = Made(); ref var p = ref t[n]; p = 9; return Sum(t);")]
  [TestCase("var t = Made(); ref int p = ref t[n]; p += 5; p <<= 1; return Sum(t);")]
  [TestCase("var t = Made(); ref var p = ref t[n]; p++; --p; ++p; var x = p++ * 10; var y = ++p; return Sum(t) + x + y;")]
  [TestCase("var t = Made(); ref var p = ref t[n]; Bump(ref p); var x = Twice(in p) + Twice(p); return Sum(t) + x;")]
  [TestCase("var t = Made(); ref var p = ref t[n]; Set(out p); return Sum(t);")]
  [TestCase("var t = Made(); ref var p = ref t[n]; var x = p = 7; return Sum(t) + x;")]
  [TestCase("var t = Made(); ref var p = ref t[n]; int x; if ((x = p) > 1) x += p; if ((p -= 1) > 1) x += p; return Sum(t) + x;")]
  [TestCase("var t = Made(); ref readonly var p = ref t[n]; t[1] = 9; return p;")]
  public void Use_ReachesTheElement(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: element types.</summary>
  [TestCase("var t = new byte[4]; ref var p = ref t[n]; p = 250; p += 10; p++; return t[n];")]
  [TestCase("var t = new sbyte[4]; ref var p = ref t[n]; p = 127; p++; return t[n];")]
  [TestCase("var t = new ushort[4]; ref var p = ref t[n]; p -= 1; p = (ushort)(p + (65536 - p >> 5)); return t[n];")]
  [TestCase("var t = new char[4]; ref var p = ref t[n]; p = 'x'; p++; return t[n];")]
  [TestCase("var t = new ulong[4]; ref var p = ref t[n]; p = ulong.MaxValue - 3; p += (ulong)n; return (int)(p >> 33) + (int)(t[n] & 255);")]
  [TestCase("var t = new double[4]; ref var p = ref t[n]; p = 1.5; p *= n; return (int)(t[n] * 10);")]
  [TestCase("var t = new bool[4]; ref var p = ref t[n]; p = n > 1; p |= n == 0; return (t[0] ? 1 : 0) + (t[3] ? 2 : 0) + (p ? 4 : 0);")]
  [TestCase("var t = new Mark[4]; ref var p = ref t[n]; p = Mark.One; p++; return p == Mark.Two ? (int)t[n] : -1;")]
  [TestCase("int[] t = [n, 5, 2]; double[] d = [1.5, n]; return Largest(t, 3) * 10 + (int)Largest(d, 2);")]
  public void Element_IsOfAnyScalarType(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: what the element is taken of, evaluated once.</summary>
  [TestCase("ref var p = ref Made()[Next(n)]; p += 5; p += 5; return p * 10 + _calls;")]
  [TestCase("State[1] = 3; ref var p = ref State[n]; p += 2; var r = Sum(State); Array.Clear(State); return r;")]
  [TestCase("ref readonly var p = ref Table[n]; return p + Table[1];")]
  [TestCase("ref var p = ref Table[n]; return p + Table[1];")]
  [TestCase("var b = new Box { At = 1 }; return b.Bump(n) * 100 + b.At;")]
  [TestCase("var c = new Cursor([1, 2, 3, 4]); return c.Add(n);")]
  [TestCase("int[][] t = [[1, 2], [3, 4, 5]]; ref var p = ref t[1][n]; t[1] = [7, 7, 7]; p = 9; return p * 10 + t[1][0];")]
  [TestCase("Span<int> s = Made(); ref var p = ref s[n]; p += 5; return Sum(s);")]
  [TestCase("Span<int> s = stackalloc int[4]; s.Clear(); ref var p = ref s[n]; var d = n - p; p = n; return Sum(s) + d;")]
  [TestCase("Span<int> s = Made(); ref var p = ref s[n]; s = s[1..]; p = 7; return Sum(s) * 10 + p;")]
  [TestCase("Span<int> s = Made(); ref var p = ref s[n]; Bump(ref p); return p;")]
  [TestCase("Span<int> s = Made(); var i = n; ref var p = ref s[i]; i = 0; Bump(ref p); return Sum(s) * 10 + p + i;")]
  [TestCase("Span<int> s = Made(); ref var p = ref s[n]; s = s[1..]; Bump(ref p); return Sum(s) * 10 + p;")]
  [TestCase("ReadOnlySpan<int> s = Made(); ref readonly var p = ref s[n]; return p * 2;")]
  [TestCase("Span<bool> s = new bool[4]; ref var p = ref s[n]; p = true; return s[2] ? 1 : 0;")]
  [TestCase("var t = Made(); ref var p = ref t[^n]; p = 9; return Sum(t);")]
  [TestCase("var t = Made(); ref var p = ref (t[(long)n]); p = 9; return Sum(t);")]
  [TestCase("var t = Made(); ref var p = ref t[2]; p = n; return Sum(t);")]
  public void Source_IsEvaluatedOnce(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 4: the variable stays with its element.</summary>
  [TestCase("var t = Made(); var i = n; ref var p = ref t[i]; i = 0; p += 5; return Sum(t) + i;")]
  [TestCase("var t = Made(); var i = n; ref var p = ref t[i++]; p += 5; return Sum(t) + i;")]
  [TestCase("var t = Made(); var u = t; ref var p = ref t[n]; t = new int[4]; p += 5; return Sum(u) * 7 + Sum(t);")]
  [TestCase("var t = Made(); var u = t; void Change() => t = new int[4]; ref var p = ref t[n]; Change(); p += 5; return Sum(u) * 7 + Sum(t);")]
  [TestCase("var t = Made(); ref var p = ref t[n]; t[n] = 8; p += t[n]; return Sum(t);")]
  [TestCase("var t = Made(); ref var p = ref t[n]; ref var q = ref t[3 - n]; (p, q) = (q, p); return Sum(t);")]
  [TestCase("var t = Made(); ref int p = ref t[n], q = ref t[p & 3]; q += p; return Sum(t);")]
  [TestCase("var t = Made(); var r = 0; for (var i = 0; i < 6; ++i) { ref var p = ref t[(i + n) & 3]; if (p > 3) continue; p += i; r = r * 5 + p; } return r;")]
  [TestCase("var t = Made(); for (ref var p = ref t[n]; p < 9; ++p) t[0]++; return Sum(t);")]
  [TestCase("var t = Made(); if (n < 9) for (ref var p = ref t[n]; p < 9; ++p) t[0]++; return Sum(t);")]
  [TestCase("var t = Made(); var i = n & 3; switch (i) { case 0: ref var p = ref t[i]; i = 1; p = 7; break; default: ref var q = ref t[i]; i = 0; q += 7; break; } return Sum(t) + i;")]
  [TestCase("var t = Made(); var i = n & 3; if (n > 9) goto next; t[0] = 5; next: ref var p = ref t[i]; i = 0; p += 2; return Sum(t) + i;")]
  public void Variable_StaysWithItsElement(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 4: the index is checked at the declaration, before anything behind it, and where the variable is not used.</summary>
  [TestCase("var t = Made(); ref var p = ref t[n]; return 5;")]
  [TestCase("var t = Made(); { ref var p = ref t[n]; } return 5;")]
  [TestCase("var t = Made(); try { ref var p = ref t[n]; _calls = 7; p = 1; } catch (IndexOutOfRangeException) { } return _calls;")]
  [TestCase("var t = Made(); try { ref var p = ref t[n]; p = Next(1); } catch (IndexOutOfRangeException) { } return _calls;")]
  [TestCase("var t = Made(); try { ref var p = ref t[n]; var x = Next(1) + p; } catch (IndexOutOfRangeException) { } return _calls;")]
  [TestCase("var t = Made(); try { ref var p = ref t[n]; var x = p + Next(1); } catch (IndexOutOfRangeException) { } return _calls;")]
  [TestCase("var t = Made(); try { ref var p = ref t[n]; if (_calls > 0 && p > 0) _calls = 5; else _calls = 6; } catch (IndexOutOfRangeException) { } return _calls;")]
  [TestCase("var t = Made(); ref var p = ref t[n]; var s = nameof(p); return s.Length;")]
  public void Index_IsCheckedAtTheDeclaration(string body) => AgreesWithDotNet(body);

  /// <summary>No copy where the array and the index keep their values, and no read of its own where the next statement reads the element first.</summary>
  [TestCase("ref var p = ref t[n]; var x = p + 1; p = x; return p;", "var x = t[n] + 1;")]
  [TestCase("ref var p = ref t[n]; p += 3; return p;", "t[n] = t[n] + 3;")]
  [TestCase("ref var p = ref t[n]; if (p > 1) p = 0; return t[0];", "if (t[n] > 1)")]
  [TestCase("ref var p = ref t[n]; return p;", "return t[n];")]
  public void Output_NamesTheElement(string body, string text) {
    var written = AgreesWithDotNet("var t = Made(); " + body);
    var function = written[written.IndexOf("int F(int n)", StringComparison.Ordinal)..];
    function = function[..function.IndexOf("\n  }", StringComparison.Ordinal)];
    Assert.That(function, Does.Contain(text).And.Not.Contain("_ = ").And.Not.Contain("_t0"));
  }

  /// <summary>A loop by reference (#4442) writes the elements of the span it walks.</summary>
  [TestCase("Span<int> s = stackalloc int[4]; foreach (ref var x in s) x += n; return Sum(s);")]
  [TestCase("var t = Made(); foreach (ref int x in t.AsSpan()) { var old = x; x ^= n; n = n * 3 + old; } return Sum(t) + n;")]
  [TestCase("var t = Made(); foreach (ref var x in t.AsSpan(1, 2)) x = 9; return Sum(t);")]
  [TestCase("var t = Made(); foreach (ref var x in t.AsSpan(0, n & 3)) x = n; return Sum(t);")]
  [TestCase("var t = Made(); foreach (ref var x in t.AsSpan()) { if (x == n) continue; if (x > 3) break; x++; --x; x <<= 1; } return Sum(t);")]
  [TestCase("var t = Made(); foreach (ref var x in t.AsSpan()) { var r = x++ * 10; x += r + ++x; } return Sum(t);")]
  [TestCase("Span<int> s = Made(); var u = s; foreach (ref var x in s) { s = s[1..]; x = 7; } return Sum(u) * 10 + s.Length;")]
  [TestCase("Span<int> s = Made(); foreach (ref var x in s) foreach (ref var y in s) { x += y; y -= n; } return Sum(s);")]
  [TestCase("foreach (ref var x in Made().AsSpan()) x = 1; return _calls;")]
  [TestCase("Span<byte> s = new byte[3]; foreach (ref var b in s) { b = (byte)((byte)(n >> 2 | n << 6) - 200); b ^= 0xD5; ++n; } return s[0] + s[1] * 256 + s[2] * 65536;")]
  [TestCase("Span<bool> s = new bool[4]; foreach (ref var x in s) x = n-- > 1; return (s[0] ? 1 : 0) + (s[1] ? 2 : 0) + (s[3] ? 4 : 0);")]
  [TestCase("Span<Mark> s = new Mark[2]; foreach (ref var x in s) x = Mark.Two; return (int)s[1];")]
  public void Loop_WritesTheElements(string body) => AgreesWithDotNet(body);

  /// <summary>The element of a loop by reference (#4442) handed on by reference is the element of the span (#3873).</summary>
  [TestCase("Span<int> s = Made(); foreach (ref var x in s) Bump(ref x); return Sum(s);")]
  [TestCase("var t = Made(); foreach (ref var x in t.AsSpan(1, 2)) { Bump(ref x); x += n; Bump(ref x); } return Sum(t);")]
  [TestCase("Span<int> s = Made(); var u = s; foreach (ref var x in s) { s = s[1..]; Bump(ref x); } return Sum(u) * 10 + s.Length;")]
  public void Loop_HandsTheElementOn(string body) => AgreesWithDotNet(body);

  /// <summary>A loop by <c>ref readonly</c> reads the element, also where the body has written it before (#4442).</summary>
  [TestCase("Span<int> s = Made(); var i = 0; var r = 0; foreach (ref readonly var x in s) { s[i++] = n; r = r * 7 + x; } return r;")]
  [TestCase("ReadOnlySpan<int> s = Made(); var r = 0; foreach (ref readonly var x in s) r = r * 7 + x; return r;")]
  public void Loop_ReadsTheElements(string body) => AgreesWithDotNet(body);

  /// <summary>A loop over a field of a cursor walks the array it began with (#4446).</summary>
  [TestCase("var c = new Cursor([1, 2, 3, 4]); var r = 0; foreach (var x in c.Data) { if (x == n) c.Move(); r = r * 7 + x; } return r * 10 + c.Data[0];")]
  [TestCase("var c = new Cursor([1, 2, 3, 4]); var r = 0; foreach (var x in c.Data) { c.Data = [5, x]; r = r * 7 + x; } return r * 10 + c.Data[c.At];")]
  [TestCase("var c = new Cursor([1, 2, 3]); var r = 0; foreach (var x in c.Data) { c.Data = []; r = r * 7 + x; } return r * 10 + c.Data.Length + c.At;")]
  [TestCase("var t = Made(); var c = new Cursor(t); foreach (ref var x in c.Data.AsSpan()) { c.Move(); x += n; } return Sum(t) + c.Data[0];")]
  public void Loop_StaysWithTheArrayOfACursor(string body) => AgreesWithDotNet(body);

  /// <summary>The loop by reference makes no variable for its element.</summary>
  [Test]
  public void LoopOutput_NamesTheElement() {
    var written = AgreesWithDotNet("Span<int> s = Made(); foreach (ref var x in s) x += n; return Sum(s);");
    var function = written[written.IndexOf("int F(int n)", StringComparison.Ordinal)..];
    Assert.That(function[..function.IndexOf("\n  }", StringComparison.Ordinal)], Does.Match(@"s\[(\w+)\] = s\[\1\] \+ n;").And.Not.Contain("var x"));
  }

  /// <summary>A loop by reference over elements that no reference reaches is refused by name, never a copy (#4442).</summary>
  [TestCase("Span<string> s = new[] { \"a\", \"b\" }; foreach (ref var x in s) x = \"cd\"; return s[0].Length;", "Span<string>")]
  [TestCase("var t = new Pair[4]; foreach (ref var x in t.AsSpan()) x.A = n; return t[0].A;", "Span<Pair>")]
  public void OtherLoop_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("var t = Made(); ref var p = ref t[n]; p = ref t[0]; return p;", "a ref variable that names another place")]
  [TestCase("var t = new int[2, 2]; ref var p = ref t[n, 0]; p = 1; return p;", "a ref variable of an element of int[*,*]")]
  [TestCase("var t = new Pair[4]; ref var p = ref t[n]; p.A = 1; return t[n].A;", "a ref variable of the type Pair")]
  [TestCase("string[] t = [\"a\", \"b\"]; ref var p = ref t[n]; p = \"c\"; return t[n].Length;", "a ref variable of the type string")]
  [TestCase("int[][] t = [[1], [2]]; ref var p = ref t[n]; p = [3]; return t[n][0];", "a ref variable of the type int[]")]
  [TestCase("var t = Made(); ref var p = ref n > 1 ? ref t[0] : ref t[1]; p = 1; return Sum(t);", "a ref expression")]
  [TestCase("var t = Made(); ref var p = ref t[n]; ref var q = ref p; q = 1; return Sum(t);", "a ref expression")]
  [TestCase("ref var p = ref Table[n]; p = 1; return p;", "a write to the static readonly array 'Table'")]
  [TestCase("ref var p = ref Table[n]; return ++p;", "a write to the static readonly array 'Table'")]
  [TestCase("var t = Made(); if (n == 0) goto first; ref var p = ref t[1]; if (n > 1) goto second; p = 4; first: return Sum(t); second: p += 2; return Sum(t);", "a variable behind a label that a skipped expression declares, p")]
  public void OtherReference_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

}
