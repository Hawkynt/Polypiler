using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>References that walk an array handed to functions (#4295), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpWalkedParameterTests {

  private static string Source(string members, string body) => $$"""
    using System; using System.Runtime.CompilerServices; using System.Runtime.InteropServices;
    public enum Mark : byte { None, One, Two }
    public static class Snippet {
      private static readonly int[] Table = [5, 6, 7, 8];
      private static int _calls;
      private static int[] Made() { ++_calls; return [1, 2, 3, 4]; }
      private static byte[] Bytes() => [1, 2, 3, 4, 5, 6, 7, 248, 249, 10, 11, 12];
      private static int Next(int i) { ++_calls; return i; }
      private static int Sum(int[] s) { var r = s.Length; foreach (var x in s) r = r * 31 + x; return r; }
      private static int Sum(byte[] s) { var r = s.Length; foreach (var x in s) r = r * 31 + x; return r; }
      {{members}}
      public static int F(int n) { _calls = 0; n &= 3; {{body}} }
    }
    """;

  private const string Start = "ref var r = ref MemoryMarshal.GetArrayDataReference(t); ";

  private static string AgreesWithDotNet(string members, string body) => CSharpSourceAgreement.Require(Source(members, body));

  /// <summary>Test design 1 and 2: what a function does with the reference, from the first to the last element.</summary>
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "return At(ref r, n) * 10 + At(ref r, 0);")]
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "return At(ref Unsafe.Add(ref r, 3), -n) * 10 + At(ref r, n);")]
  [TestCase("private static void Put(ref int x, int i, int v) { x = v; Unsafe.Add(ref x, i) += v; x++; }", "Put(ref r, n, 9); return Sum(t);")]
  [TestCase("private static void Put(ref int x, int i, int v) { x = v; Unsafe.Add(ref x, i) += v; x++; }", "Put(ref Unsafe.Add(ref r, n), -n, 9); return Sum(t);")]
  [TestCase("private static void Bump(ref int x) => x += 3; private static int Walk(ref int x, int i) { Bump(ref x); Bump(ref Unsafe.Add(ref x, i)); return x; }", "return Walk(ref r, n) + Sum(t);")]
  [TestCase("private static int Walk(ref int x, int i) { ref var p = ref Unsafe.Add(ref x, i); p *= 5; ref var q = ref Unsafe.Subtract(ref p, i); return q; }", "return Walk(ref r, n) + Sum(t);")]
  [TestCase("private static int Count(ref int x, int n) => n < 0 ? 0 : Unsafe.Add(ref x, n) + 3 * Count(ref x, n - 1);", "return Count(ref r, n);")]
  [TestCase("private static int Count(ref int x, int n) => n == 0 ? x : x + 3 * Count(ref Unsafe.Add(ref x, 1), n - 1);", "return Count(ref r, n);")]
  public void Function_WalksTheArray(string members, string body) => AgreesWithDotNet(members, "var t = Made(); " + Start + body);

  /// <summary>Test design 3: a function that only hands the reference on walks it too.</summary>
  [TestCase("private static int Load(ref int x, int i) => Unsafe.Add(ref x, i); private static bool Same(ref int x, int i, int j) => Load(ref x, i) == Load(ref x, j);", "return Same(ref r, n, 2) ? 1 : 0;")]
  [TestCase("private static bool Same(ref int x, int i, int j) => Load(ref x, i) == Load(ref x, j); private static int Load(ref int x, int i) => Unsafe.Add(ref x, i);", "return Same(ref Unsafe.Add(ref r, 1), n - 1, 1) ? 1 : 0;")]
  [TestCase("private static int Even(ref int x, int n) => n == 0 ? 1 : Odd(ref x, n - 1); private static int Odd(ref int x, int n) => n == 0 ? Unsafe.Add(ref x, 2) : Even(ref Unsafe.Add(ref x, 1), n - 1);", "return Even(ref r, n);")]
  public void Reference_IsHandedOn(string members, string body) => AgreesWithDotNet(members, "var t = Made(); " + Start + body);

  /// <summary>Test design 4: element types, a static table, kinds of functions.</summary>
  [TestCase("private static void Put(ref byte x, int i) => Unsafe.Add(ref x, i) += 250;", "var t = Bytes(); " + Start + "Put(ref r, n); return Sum(t);")]
  [TestCase("private static void Put(ref bool x, int i) => Unsafe.Add(ref x, i) = true;", "var t = new bool[4]; " + Start + "Put(ref r, n); return t[0] ? 1 : t[3] ? 2 : 4;")]
  [TestCase("private static void Put(ref Mark x, int i) => Unsafe.Add(ref x, i) = Mark.Two;", "var t = new Mark[4]; " + Start + "Put(ref r, n); return (int)t[n] * 10 + (int)t[0];")]
  [TestCase("private static void Put(ref double x, int i) => Unsafe.Add(ref x, i) = i * 1.5;", "var t = new double[4]; " + Start + "Put(ref r, n); return (int)(t[n] * 10);")]
  [TestCase("private static T At<T>(ref T x, int i) => Unsafe.Add(ref x, i);", "var t = Made(); " + Start + "var b = Bytes(); return At(ref r, n) * 10 + At(ref MemoryMarshal.GetArrayDataReference(b), n + 7);")]
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "return At(ref MemoryMarshal.GetArrayDataReference(Table), n);")]
  [TestCase("private static int At(ref int x) => Unsafe.Add(ref x, 1); private static int At(ref byte x) => Unsafe.Add(ref x, 2);", "return At(ref MemoryMarshal.GetArrayDataReference(Table)) * 10 + At(ref MemoryMarshal.GetArrayDataReference(Bytes()));")]
  [TestCase("", "var t = Made(); " + Start + "return At(ref r, n) + At(ref Unsafe.Add(ref r, 1), 0); static int At(ref int x, int i) => Unsafe.Add(ref x, i);")]
  [TestCase("internal sealed class Box { private byte[] _data = [1, 2, 3, 4, 5, 6, 7, 8]; private int _at; private static uint Load(ref byte x, ref int at) { var v = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref x, at)); at += 2; return v; } internal int Read() => (int)(Load(ref MemoryMarshal.GetArrayDataReference(this._data), ref this._at) ^ Load(ref MemoryMarshal.GetArrayDataReference(this._data), ref this._at)) + this._at; }", "return new Box().Read() + n;")]
  public void Function_IsOfAnyKind(string members, string body) => AgreesWithDotNet(members, body);

  /// <summary>Test design 5: arguments are evaluated once, in the order they are written.</summary>
  [TestCase("private static int At(ref int x, int i, int k) => Unsafe.Add(ref x, i) * 10 + k;", "var i = 0; var x = At(ref Unsafe.Add(ref r, i++), i, i++); return x * 10 + i;")]
  [TestCase("private static int At(ref int x, int i, int k) => Unsafe.Add(ref x, i) * 10 + k;", "return At(ref Unsafe.Add(ref r, Next(1)), Next(n) - 1, _calls);")]
  [TestCase("private static int At(ref int x, int i, int k) => Unsafe.Add(ref x, i) * 10 + k;", "return At(i: n, k: 4, x: ref r);")]
  [TestCase("private static int At(ref int x, ref int i) { ++i; return Unsafe.Add(ref x, i) * 10 + x; }", "var i = 0; return At(ref Unsafe.Add(ref r, i), ref i) + i;")]
  [TestCase("private static int Two(ref int x, ref int y, int i) { Unsafe.Add(ref x, i) = 9; return Unsafe.Add(ref y, i) * 10 + Unsafe.Subtract(ref y, 1); }", "return Two(ref r, ref Unsafe.Add(ref r, 1), n & 1);")]
  [TestCase("private static int At(ref int x, int x_index) => Unsafe.Add(ref x, x_index);", "return At(ref Unsafe.Add(ref r, 1), n - 1);")]
  public void Arguments_AreEvaluatedInOrder(string members, string body) => AgreesWithDotNet(members, "var t = Made(); " + Start + body);

  private const string Refill = "private static void Refill(ref byte input, ref int at, ref ulong bits, ref int count) { bits |= Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref input, at)) << count; at += (63 - count) >> 3; count |= 56; }";
  private const string Copy = "private static void Copy(ref byte destination, int distance, int length) { ref var source = ref Unsafe.Subtract(ref destination, distance); for (var i = 0; i < length; ++i) Unsafe.Add(ref destination, i) = Unsafe.Add(ref source, i); }";

  /// <summary>An index is a parameter only where a call gives another element than the first.</summary>
  [Test]
  public void Index_IsPassedWhereACallNeedsIt() {
    var written = AgreesWithDotNet(Refill + Copy, "var t = new byte[24]; " + Start + "for (var k = 0; k < 4; ++k) Unsafe.Add(ref r, k) = (byte)(k + 1); "
      + "ulong bits = 0; int at = n, count = 5; Refill(ref r, ref at, ref bits, ref count); Copy(ref Unsafe.Add(ref r, 4), n + 1, 12); return Sum(t) + (int)bits + at + count;");
    Assert.That(written, Does.Contain("Refill(byte[] input, ref int at,").And.Contain("Copy(byte[] destination, int destination_index, int distance, int length)").And.Not.Contain("Unsafe"));
  }

  /// <summary>Test design 2: behind the end .NET has no defined behavior, and the module traps.</summary>
  [TestCase(3, "4")]
  [TestCase(4, null)]
  [TestCase(-1, null)]
  public void Access_OutsideTheArray_Traps(int index, string? expected) {
    var module = PrototypeFixture.Import("Snippet.cs", Source("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", $"var t = Made(); {Start}return At(ref r, {index});"));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [0])), Is.EqualTo(expected ?? PrototypeFixture.Trap(IrTrap.IndexOutOfRange)));
  }

  /// <summary>Test design 6: what stays refused, by name.</summary>
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "var x = n; return At(ref x, 0);", "a reference other than one into an array, handed to At, which walks it")]
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "var t = Made(); return At(ref t[n], 0);", "handed to At, which walks it")]
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "Span<int> s = Made(); return At(ref s[n], 0);", "handed to At, which walks it")]
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "return At(ref _calls, 0);", "handed to At, which walks it")]
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i); public static int G(ref int x) => At(ref x, 0);", "return n;", "handed to At, which walks it")]
  [TestCase("public static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "return n;", "Unsafe.Add of a reference other than one into an array")]
  [TestCase("private static int At(in int x, int i) => Unsafe.Add(ref Unsafe.AsRef(in x), i);", "return n;", "Unsafe.Add of a reference other than one into an array")]
  [TestCase("private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "var t = Made(); " + Start + "return At(i: Next(n), x: ref Unsafe.Add(ref r, _calls));", "named arguments with effects in an order other than that of the parameters")]
  [TestCase("private delegate int Walker(ref int x, int i); private static int At(ref int x, int i) => Unsafe.Add(ref x, i);", "Walker w = At; var t = Made(); " + Start + "return w(ref r, n);", "a ref parameter of a delegate")]
  public void OtherReference_IsRefused(string members, string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(members, body), named);

}
