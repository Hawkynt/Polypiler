using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Variables of a <c>ref struct</c>, whose fields are variables and whose members take the fields they use
/// (#3552), held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpCursorTests {

  private const string Msb = """
    private ref struct Reader(ReadOnlySpan<byte> data) {
      private readonly ReadOnlySpan<byte> _data = data;
      private int _byte;
      private int _bit;
      public readonly bool AtEnd => this._byte >= this._data.Length;
      public int Bit() {
        if (this._byte >= this._data.Length)
          return 0;
        var bit = (this._data[this._byte] >> (7 - this._bit)) & 1;
        if (++this._bit == 8) {
          this._bit = 0;
          ++this._byte;
        }
        return bit;
      }
      public int Bits(int count) {
        var value = 0;
        for (var i = 0; i < count; ++i)
          value = value << 1 | this.Bit();
        return value;
      }
    }
    """;

  private const string Lsb = """
    private ref struct Reader {
      private readonly ReadOnlySpan<byte> _data;
      private int _pos;
      private uint _held;
      private int _left;
      public Reader(ReadOnlySpan<byte> data, int start) { this._data = data; this._pos = start + 0; _held = 0; }
      private void Fill(int count) {
        while (_left < count) {
          if (_pos >= _data.Length)
            throw new InvalidOperationException("end");
          _held |= (uint)_data[_pos++] << _left;
          _left += 8;
        }
      }
      public int Peek(int count) { Fill(count); return (int)(_held & ((1u << count) - 1)); }
      public void Skip(int count) { _held >>= count; _left -= count; }
      public int Bits(int count) { var value = this.Peek(count); this.Skip(count); return value; }
    }
    """;

  private const string At = "private ref struct At(int start) { public int Value = start; public int Next() => ++this.Value; public int Add(int n) { this.Value += n; return this.Value; } public readonly int Plus(int n) => this.Value + n; } ";

  private static IrModule AgreesWithDotNet(string members) {
    var source = $"using System; using System.Collections.Generic; public static class Snippet {{ {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in new[] { -1, 0, 1, 2, 3, 9 }) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back\n{text}");
      }
    });
    return module;
  }

  private static void IsRefused(string members, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", $"using System; using System.Collections.Generic; public static class Snippet {{ {members} }}");
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

  private static IrFunction Function(IrModule module, string name) => module.Functions.Single(function => function.Name == name);

  /// <summary>Test design 1: readers and a writer of bits, with a primary constructor and with one that has a body.</summary>
  [TestCase(Msb + "public static int F(int n) { byte[] data = [0xA5, 0x3C, 0x7E]; var bits = new Reader(data); var a = bits.Bits(3); var b = bits.Bits(n + 2); return bits.AtEnd ? -a : a * 100000 + b * 10 + bits.Bit(); }")]
  [TestCase(Lsb + "public static int F(int n) { byte[] data = [0xA5, 0x3C, 0x7E]; var bits = new Reader(data, 0); var a = bits.Bits(3); return a * 100000 + bits.Bits(n + 2) * 10 + bits.Bits(n + n); }")]
  [TestCase("private ref struct Writer(Span<byte> output) { private readonly Span<byte> _output = output; private int _bit; public void Put(int bit) { this._output[this._bit >> 3] |= (byte)(bit << (this._bit & 7)); ++this._bit; } } public static int F(int n) { var output = new byte[2]; var bits = new Writer(output); for (var i = 0; i < 10 + n; ++i) bits.Put((n * 7 + i) % 3 & 1); return output[0] << 8 | output[1]; }")]
  public void Reader_MovesItsVariables(string members) {
    var module = AgreesWithDotNet(members);
    Assert.That(module.Types, Is.Empty);
  }

  /// <summary>Test design 1: a member takes what it uses, by reference what it writes, and the variable of a view is the parameter itself.</summary>
  [Test]
  public void Member_TakesTheFieldsItUses() {
    var module = AgreesWithDotNet(Msb + "public static int F(int n) { byte[] data = [0xA5, 0x3C]; var bits = new Reader(data); return bits.Bits(n) + (bits.AtEnd ? 1 : 0); }");
    Assert.Multiple(() => {
      Assert.That(Function(module, "Reader_Bits").Parameters.Select(parameter => (parameter.Name, parameter.Mode)),
        Is.EqualTo(new[] { ("count", IrLocalMode.Value), ("data", IrLocalMode.Value), ("byte", IrLocalMode.Ref), ("bit", IrLocalMode.Ref) }));
      Assert.That(Function(module, "Reader_AtEnd").Parameters.Select(parameter => (parameter.Name, parameter.Mode)), Is.EqualTo(new[] { ("data", IrLocalMode.Value), ("byte", IrLocalMode.Value) }));
      Assert.That(Function(module, "F").Locals.Select(local => local.Name), Is.EqualTo(new[] { "data", "bits_data", "bits_byte", "bits_bit" }));
      Assert.That(module.Functions.Where(function => function.IsPublic).Select(function => function.Name), Is.EqualTo(new[] { "F" }));
    });
  }

  /// <summary>Test design 2: every type of field, written by a member or not.</summary>
  [TestCase("private enum Day { Monday, Friday } private ref struct S { public bool B; public byte U; public ulong L; public double D; public char C; public Day E; public string T; public int[] A; public S(int n) { T = \"a\"; A = [1, 2]; } public void Go(int n) { B = !B; U -= 1; L = L * 3 + 7; D += 0.5; C = 'x'; E = Day.Friday; T = T + \"b\"; A = [n, 2, 3]; } } public static string F(int n) { var s = new S(n); s.Go(n); s.Go(n + 1); return $\"{s.B} {s.U} {s.L} {s.D} {s.C} {(int)s.E} {s.T} {s.A[0]} {s.A.Length}\"; }", TestName = "Fields_OfEveryType")]
  [TestCase("private sealed class Node { public int V; } private ref struct S(Node node) { private Node _node = node; private readonly List<int> _all = new(); public Memory<byte> Memory; public int Go(int n) { this._node.V += n; this._all.Add(this._node.V); this._node = new Node(); return this._all.Count * 100 + this._all[0] + this.Memory.Length; } } public static int F(int n) { var node = new Node(); node.V = 5; var s = new S(node); var none = s.Go(n); s.Memory = new byte[3]; return none * 1000 + s.Go(n); }", TestName = "Fields_ThatAreObjects")]
  [TestCase("private struct P { public int X; public int Y; public readonly int Sum() => X + Y; } private ref struct S(P p) { public P Point = p; private int _n; public P None; public int Go() => ++_n * this.Point.X + Point.Sum() + None.X; } public static int F(int n) { var p = new P { X = n, Y = 3 }; var s = new S(p); var none = s.Go(); s.None = p; return none + s.Go() + s.Point.Y; }", TestName = "Fields_ThatAreStructs")]
  [TestCase("private ref struct S { public int[] A; public int? N; public Func<int, int> G; public ReadOnlySpan<byte> V; public int Go() => (A == null ? 1 : 0) + (N == null ? 2 : 0) + (G == null ? 4 : 0) + V.Length; } public static int F(int n) { var s = new S(); var before = s.Go(); s.A = [n]; s.N = n; s.G = x => x * 2; s.V = [1, 2, 3]; return before * 100 + s.Go() + s.G(s.A[0]); }", TestName = "Fields_WithoutAValue")]
  public void Field_IsAVariable(string members) => AgreesWithDotNet(members);

  /// <summary>Test design 2: what the caller reads, writes and steps, and a member that calls itself.</summary>
  [TestCase("public static int F(int n) { var at = new At(n); at.Value += 3; at.Value = at.Value * 2; ++at.Value; var x = at.Value++; return x * 100 + at.Value + at.Next(); }")]
  [TestCase("public static int F(int n) { var at = new At(n); int[] a = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]; return a[at.Value++] * 100 + a[at.Value] + a[++at.Value]; }")]
  [TestCase("public static int F(int n) { var at = new At(n); int a, b; a = b = at.Next(); a += at.Value = 4; return a * 100 + b * 10 + at.Value; }")]
  [TestCase("public static int F(int n) { var at = new At(n); var a = new int[20]; a[at.Value + 1] = at.Next(); a[at.Value] += at.Add(2); return a[n + 1] * 100 + a[0] + at.Value; }")]
  [TestCase("private ref struct S(int n) { private int _n = n; private int _sum; public int Down() { if (_n <= 0) return _sum; _sum += _n--; return this.Down(); } } public static int F(int n) { var s = new S(n); return s.Down() * 10 + s.Down(); }")]
  [TestCase("private ref struct S(int n) { private int _a = n; private int _b = 1; public void Swap() { (this._a, this._b) = (this._b, this._a); } public int Set() { int c; c = _a = _b; _a = 7; return c * 10 + _a; } } public static int F(int n) { var s = new S(n); s.Swap(); return s.Set() * 100 + s.Set(); }")]
  [TestCase("private ref struct S(int n) { private int _n = n; private static void Inc(ref int x) => x += 2; private static void Out(out int x) => x = 9; public int Go() { Inc(ref this._n); Inc(ref _n); var a = _n; Out(out _n); return a * 100 + _n; } } public static int F(int n) { var s = new S(n); return s.Go() + s.Go(); }")]
  public void Field_IsReadAndWritten(string members) => AgreesWithDotNet((members.Contains("At(", System.StringComparison.Ordinal) ? At : "") + members);

  /// <summary>Test design 3: parameters of the primary constructor kept, not kept and both, and what the initializers and constructors give.</summary>
  [TestCase("private ref struct S(int a, int b, int c) { private readonly int _a = a; public int Both = b + a; public int Go() => this._a * 100 + b * 10 + Both; public int C => c = c + 1; } public static int F(int n) { var s = new S(n, n + 1, 5); return s.Go() * 100 + s.C + s.C; }")]
  [TestCase("private ref struct S(int start, int size = 4) { public readonly int End = start + size; public int At { get; private set; } = start; public readonly int Left => End - At; public bool Move() { ++At; return At < End; } } public static int F(int n) { var s = new S(n); var c = 0; while (s.Move()) ++c; return c * 100 + s.At * 10 + s.Left; }")]
  [TestCase("private ref struct S(int data) { private int _data = data * 2; public int Go() { var d = data; _data += d; return _data + data; } } public static int F(int n) { var data = n; var s = new S(data); var s_data = 3; return s.Go() + s_data; }")]
  [TestCase("private ref struct S { private int _a = 3, _b; public int C; public S(int a) => C = a; public S(int a, long b) { this._b = a; _b = _b + (int)b; C = _a + _b; _a = 0; } public int Go() => _a * 100 + _b * 10 + C; } public static int F(int n) { var s = new S(n); var t = new S(n, 2L); return s.Go() * 1000 + t.Go(); }")]
  [TestCase("private ref struct S { private readonly int _a; private readonly int _b; public S(int a) { _a = a; _b = this.Twice(); } private int Twice() => _a * 2; public int Go() => _a + _b; } public static int F(int n) { var s = new S(n); return s.Go(); }")]
  [TestCase("private static int _calls; private static int Next(int n) => _calls = _calls * 10 + n; private ref struct S(int a, int b) { private readonly int _x = Next(3); private readonly int _y = b; private readonly int _z = a; public int Go() => _x * 10000 + _y * 100 + _z; } public static int F(int n) { _calls = 0; var s = new S(Next(1), Next(2)); return s.Go(); }")]
  [TestCase("private ref struct S() { private int _a = 7; public int Go() => ++_a; } private ref struct T(int x) { private int _a = 7; public int Go() => ++_a + x; } public static int F(int n) { var s = new S(); var t = new T(); return s.Go() * 100 + t.Go() + n; }")]
  [TestCase("private ref struct S(int n) { private readonly int _n = n; public int Go(int m) { if (m == 0) return _n; var inner = new S(_n + m); return inner.Go(m - 1) * 2 + _n; } } public static int F(int n) { var s = new S(2); return s.Go(Math.Abs(n)); }")]
  [TestCase("private ref struct S(long wide, int same) { private readonly double _d = wide; private readonly long _w = same; public double Go() => _d / 2 + _w; } public static double F(int n) { var s = new S(n, n); return s.Go(); }")]
  [TestCase("private static int _calls; private static int Next() => ++_calls; private ref struct S { public S(int a, int b, int c) { } public int Go() => 7; } public static int F(int n) { _calls = 0; var s = new S(n, 4, Next()); return s.Go() * 10 + _calls; }")]
  [TestCase("private ref struct S(ReadOnlySpan<byte> data) { private readonly ReadOnlySpan<byte> _data = data; private readonly ReadOnlySpan<byte> _rest = data[1..]; private readonly int _end = (data.Length); public int Go() => _data[0] * 100 + _rest[0] * 10 + _end; } public static int F(int n) { byte[] all = [3, 1, 4]; var s = new S(all); return s.Go() + n; }")]
  public void Constructor_GivesTheFields(string members) => AgreesWithDotNet(members);

  /// <summary>A field nothing reads has no variable where it is given a constant or nothing (#4448); what else it is given still runs.</summary>
  [TestCase("private ref struct S(int n) { public int N = n; public int At = 1; }", "N")]
  [TestCase("private ref struct S(int n) { public int N = n; public int At { get; } = 1; public int None { get; set; } public int[] Rows { get; set; } }", "N")]
  [TestCase("private ref struct S { public int N; public int At; public long To; public S(int n) { N = n; At = 1; this.To = 2; } }", "N")]
  [TestCase("private ref struct S { public int At = 3; public int N => 4; public S(int n) => At = 5; }", "")]
  [TestCase("private ref struct S(int n) { public int N = n; public int At = Made(n); }", "n,N,At")]
  [TestCase("private ref struct S(int n) { public int At = 1; public int N => n + At; }", "n,At")]
  [TestCase("private ref struct S(int n) { public int At = 1; public int N { get { At = 2; return n; } } }", "n,At")]
  public void Field_NothingReads(string type, string kept) {
    var module = AgreesWithDotNet($"private static int _made; private static int Made(int n) => _made += n; {type} public static int F(int n) {{ _made = 0; var s = new S(n); return s.N * 10 + _made; }}");
    Assert.That(module.Functions.Single(function => function.Name == "F").Locals.Where(local => local.Name.StartsWith("s_", System.StringComparison.Ordinal)).Select(local => local.Name["s_".Length..]), Is.EqualTo(kept.Split(',', System.StringSplitOptions.RemoveEmptyEntries)));
  }

  /// <summary>Test design 3: names that would hide a constant, a variable or a parameter.</summary>
  [TestCase("private const int Limit = 5; private ref struct S(int limit) { private int _limit = limit; private int _0 = 1; private int _Limit = 2; public int Go(int limit) => _limit * 100 + limit * 10 + Limit + _0 + _Limit; } public static int F(int n) { var s = new S(n); return s.Go(3); }")]
  [TestCase("private static readonly int[] table = [4, 5, 6]; private ref struct S(int n) { private int _table = n; private int _i; public int Go() { _table += table[_i++]; return _table; } } public static int F(int n) { var s = new S(n); return s.Go() * 100 + s.Go(); }")]
  public void Name_IsFree(string members) => AgreesWithDotNet(members);

  /// <summary>Test design 4: the arguments run first, and what they do to the cursor is seen by the member.</summary>
  [TestCase("public static int F(int n) { var at = new At(n); return at.Plus(at.Next()) * 100 + at.Plus(at.Value++) + at.Add(at.Add(3)); }")]
  [TestCase("public static int F(int n) { var at = new At(n); return at.Next() * 100 + (at.Next() - at.Value) * 10 + (at.Value - at.Next()); }")]
  [TestCase("private ref struct S(int n) { private int _n = n; public int Go(int a, int b = 2, int c = 3) => ++_n * 1000 + a * 100 + b * 10 + c; public int Go(long a) => 5; public int Go(string a) => _n; } public static int F(int n) { var s = new S(n); return s.Go(1) + s.Go(c: 4, a: 7) + s.Go(3L) + s.Go(\"\"); }")]
  [TestCase("private ref struct S(int n) { public const int Size = 4; private static readonly int[] Table = [3, 1, 4]; private static int _made; public static int Made => _made; public static int Twice(int x) => x * 2; private int _n = n; public int Go() { ++_made; return Twice(_n) + Table[1] + Size; } } public static int F(int n) { var before = S.Made; var s = new S(n); return s.Go() * 10 + S.Size + S.Twice(2) + S.Made - before; }")]
  [TestCase("private ref struct S(ReadOnlySpan<byte> data) { private readonly ReadOnlySpan<byte> _data = data; private int _pos; public bool TryTake(out int value) { value = 0; if (_pos >= _data.Length) return false; value = _data[_pos++]; return true; } } public static int F(int n) { byte[] all = [3, 1, 4]; var s = new S(all.AsSpan(1)); var sum = n; while (s.TryTake(out var value)) sum = sum * 10 + value; return sum; }")]
  public void Argument_RunsBeforeTheMember(string members) => AgreesWithDotNet((members.Contains("At(", System.StringComparison.Ordinal) ? At : "") + members);

  /// <summary>Test design 5: none and several of everything, and the places a variable can stand in.</summary>
  [TestCase("private ref struct S { public int Go() => 3; } public static int F(int n) { var s = new S(); return s.Go() + n; }")]
  [TestCase("private ref struct S { public static int Go() => 4; public readonly int Me() => 5; } public static int F(int n) { S s = new(); return n + S.Go() * s.Me(); }")]
  [TestCase("public static int F(int n) { var a = new At(n); var b = new At(10); a.Next(); b.Add(a.Value); return a.Value * 100 + b.Value; }")]
  [TestCase("public static int F(int n) { var sum = 0; for (var i = 0; i < 4; ++i) { var at = new At(i * n); sum += at.Next() + at.Next(); } return sum; }")]
  [TestCase("public static int F(int n) { { var at = new At(n); n += at.Next(); } { var at = new At(n); n += at.Next(); } return n; }")]
  [TestCase("public static int F(int n) { switch (n) { case 1: var at = new At(n); at.Next(); return at.Next(); case 2: return 1; default: return 0; } }")]
  [TestCase("public static int F(int n) { for (var at = new At(0); at.Value < 5; at.Next()) n += at.Value; return n; }")]
  [TestCase("private sealed class C { private int _k = 2; public int Go(int n) { var at = new At(n + this._k); this._k = at.Next(); return this._k + (at).Value; } } public static int F(int n) => new C().Go(n);")]
  [TestCase("private readonly ref struct S(int n) { public readonly int N = n; public int Twice => N * 2; public int Go() => Twice + N; } public static int F(int n) { var s = new S(n); return s.Go() + s.N; }")]
  public void Variable_StandsAnywhere(string members) => AgreesWithDotNet(At + members);

  /// <summary>Test design 6: what a member, an initializer and the constructor's arguments throw.</summary>
  [TestCase("private ref struct S(int[] all) { private readonly int[] _all = all; private int _i; public int Next() => this._all[this._i++]; } public static int F(int n) { var s = new S([1, 2]); var sum = 0; for (var i = 0; i < n; ++i) sum += s.Next(); return sum; }")]
  [TestCase("private ref struct S(int[] all, int i) { private readonly int _first = all[i]; public int First => _first > 1 ? _first : throw new InvalidOperationException(\"small\"); } public static int F(int n) { var s = new S([1, 2], n); return s.First; }")]
  [TestCase("private ref struct S(ReadOnlySpan<byte> data) { private readonly ReadOnlySpan<byte> _data = data; public int At(int i) => _data[i]; } public static int F(int n) { byte[] all = [1, 2]; var s = new S(all); return s.At(n); }")]
  public void Trap_IsThatOfTheBuild(string members) => AgreesWithDotNet(members);

  /// <summary>Test design 7: the declarations out of scope.</summary>
  [TestCase("private ref partial struct S { }", "a partial struct")]
  [TestCase("[Obsolete] private ref struct S { }", "the attribute Obsolete")]
  [TestCase("private ref struct S<T> { }", "a generic ref struct")]
  [TestCase("private ref struct S : IDisposable { public void Dispose() { } }", "a ref struct that implements an interface")]
  [TestCase("private ref struct S(in int n) { }", "a constructor parameter with a modifier")]
  [TestCase("private ref struct S { public S(ref int n) { } }", "a constructor parameter with a modifier")]
  [TestCase("private ref struct S { private ref int _n; }", "a ref field")]
  [TestCase("private unsafe ref struct S { private fixed int _n[4]; }", "a unsafe struct")]
  [TestCase("private ref struct S { private volatile int _n; }", "a volatile field of a struct")]
  [TestCase("private ref struct S { [Obsolete] public int N { get; set; } }", "the attribute [Obsolete] on a property")]
  [TestCase("private ref struct S { static S() { } }", "a static constructor")]
  [TestCase("private ref struct S(int n) { public S() : this(1) { } public int N => n; }", "a constructor of a ref struct that calls another")]
  [TestCase("private ref struct S { public static bool operator !(S s) => true; }", "an operator of a struct")]
  [TestCase("private ref struct S { public int N { get => 1; set { } } }", "the property N of a struct")]
  [TestCase("private ref struct S { private ReadOnlySpan<byte> _data; public void Go() => _data = _data[1..]; }", "the method Go of a struct, which writes the field _data of the type readonly span<u8>")]
  [TestCase("private struct P { public int X; } private ref struct S { private P _p; public int Go { get { return this._p.X++; } } }", "the property Go of a struct, which writes the field _p of the type P")]
  [TestCase("private ref struct S { private int _n; private int Next() => ++_n; public readonly int Go() => Next(); }", "the method Go of a struct, which is readonly and calls one that writes the struct")]
  [TestCase("private ref struct S(int n) { private readonly int _n = n++; }", "a parameter of a primary constructor written in an initializer")]
  public void Declaration_IsRefused(string declaration, string construct) => IsRefused(declaration + " public static int F(int n) => n;", construct);

  /// <summary>Test design 7: the uses out of scope.</summary>
  [TestCase("var a = new At(n); var b = a; return b.Value;", "a variable of the ref struct At that is not made by a constructor")]
  [TestCase("At a = default; return a.Value;", "a variable of the ref struct At that is not made by a constructor")]
  [TestCase("At a; a.Value = 1; return a.Value;", "a variable of the ref struct At that is not made by a constructor")]
  [TestCase("var a = new At(n) { Value = 3 }; return a.Value;", "a variable of the ref struct At that is not made by a constructor")]
  [TestCase("var a = new At(n); a = new At(2); return a.Value;", "the ref struct At as a value")]
  [TestCase("var a = new At(n); return G(a); static int G(At at) => at.Value;", "the ref struct At as a value")]
  [TestCase("return new At(n).Next();", "a member of the ref struct At that is in no variable")]
  [TestCase("return new At(n).Value;", "a member of the ref struct At that is in no variable")]
  public void Use_IsRefused(string body, string construct) => IsRefused(At + $"public static int F(int n) {{ {body} }}", construct);

  /// <summary>Test design 7: a parameter, a result, a field given to a member of the same cursor, a constructor with logic.</summary>
  [TestCase(At + "private static At G(int n) => new At(n); public static int F(int n) => n;", "the ref struct At as a value")]
  [TestCase("private ref struct S { public int N; public void Go(ref int x) { x = 1; N += x; } } public static int F(int n) { var s = new S(); s.Go(ref s.N); return s.N; }", "a field of the ref struct S passed by reference to a member of it")]
  [TestCase("private ref struct S { private int _n; public S(int n) { if (n < 0) throw new Exception(); _n = n; } } public static int F(int n) { var s = new S(n); return n; }", "a constructor of a ref struct that does more than assign its fields")]
  [TestCase("private ref struct S { private int _n; public S(int n) { n += 1; _n = n; } } public static int F(int n) { var s = new S(n); return n; }", "a constructor of a ref struct that does more than assign its fields")]
  [TestCase("private ref struct S { private int _n; private static int _m; public S(int n) { _m = n; } } public static int F(int n) { var s = new S(n); return n; }", "a constructor of a ref struct that does more than assign its fields")]
  [TestCase("private ref struct S { private int _a, _b; public S(int n) { _a = _b; _b = n; } } public static int F(int n) { var s = new S(n); return n; }", "a constructor of a ref struct that reads a field before it gives it a value")]
  [TestCase("private ref struct S { public string T; } public static int F(int n) { var s = new S(); return s.T == null ? 1 : n; }", "a field of the type str of a ref struct without a value")]
  public void Shape_IsRefused(string members, string construct) => IsRefused(members, construct);

}
