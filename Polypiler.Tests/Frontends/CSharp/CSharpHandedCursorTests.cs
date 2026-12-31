using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// A <c>ref struct</c> handed to a function by reference (#3914) and parameters that are <c>scoped</c> (#3915), held
/// against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpHandedCursorTests {

  private const string Reader = """
    private ref struct Reader(ReadOnlySpan<byte> data) {
      private readonly ReadOnlySpan<byte> _data = data;
      private int _pos;
      public int Calls;
      public readonly int Left => this._data.Length * 8 - this._pos;
      public readonly int Peek(int count) {
        var value = 0;
        for (var i = 0; i < count; ++i)
          value = value << 1 | ((this._pos + i) >> 3 < this._data.Length ? this._data[(this._pos + i) >> 3] >> (7 - ((this._pos + i) & 7)) & 1 : 0);
        return value;
      }
      public int Read(int count) {
        if (count > this.Left)
          throw new InvalidOperationException("end");
        var value = this.Peek(count);
        this._pos += count;
        ++this.Calls;
        return value;
      }
    }
    private static readonly byte[] Data = [0xA5, 0x3C, 0x7E, 0x11];
    """;

  private static readonly int[] _arguments = [-1, 0, 1, 2, 3, 9];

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
      foreach (var n in _arguments) {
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

  private static (string, IrLocalMode)[] Parameters(IrModule module, string name) => [.. module.Functions.Single(function => function.Name == name).Parameters.Select(parameter => (parameter.Name, parameter.Mode))];

  /// <summary>Test design 1: a function takes the fields it, and what it hands the cursor to, use: by reference what they write.</summary>
  [Test]
  public void Function_TakesTheFieldsItUses() {
    var module = AgreesWithDotNet(Reader + """
      private static int Code(ref Reader bits, int width) { var top = bits.Peek(width); return Skip(ref bits, width) + top; }
      private static int Skip(ref Reader reader, int count) => reader.Read(count) * 0;
      private static int Look(in Reader bits) => bits.Peek(3) + bits.Left;
      public static int F(int n) { var bits = new Reader(Data); var a = Code(ref bits, 5); return a * 1000 + Look(in bits) * 10 + Code(ref bits, n + 1) + Look(bits); }
      """);
    Assert.Multiple(() => {
      Assert.That(Parameters(module, "Code"), Is.EqualTo(new[] { ("width", IrLocalMode.Value), ("bits_data", IrLocalMode.Value), ("bits_pos", IrLocalMode.Ref), ("bits_Calls", IrLocalMode.Ref) }));
      Assert.That(Parameters(module, "Look"), Is.EqualTo(new[] { ("bits_data", IrLocalMode.Value), ("bits_pos", IrLocalMode.Value) }));
      Assert.That(module.Types, Is.Empty);
    });
  }

  /// <summary>Test design 2: what the function does to the cursor, and where the cursor comes from.</summary>
  [TestCase("private static void Go(ref Reader r) { r.Calls = 3; r.Calls += 2; ++r.Calls; r.Calls *= 2; } public static int F(int n) { var r = new Reader(Data); Go(ref r); return r.Calls + r.Left + n; }", TestName = "Handed_FieldsAreWritten")]
  [TestCase("private static void Go(ref Reader r) { int[] a = [1, 2, 3, 4]; r.Calls = a[r.Calls++] + a[r.Calls]; } public static int F(int n) { var r = new Reader(Data); Go(ref r); return r.Calls + r.Left + n; }", TestName = "Handed_AStepInside")]
  [TestCase("private static int Down(ref Reader r, int depth) => depth <= 0 ? r.Calls : r.Read(1) + Down(ref r, depth - 1) * 2; public static int F(int n) { var r = new Reader(Data); return Down(ref r, n) * 100 + r.Left; }", TestName = "Handed_ToItself")]
  [TestCase("private static int Even(ref Reader r, int d) => d <= 0 ? 0 : Odd(d - 1, ref r) + 1; private static int Odd(int d, ref Reader r) { ++r.Calls; return d <= 0 ? 7 : Even(ref r, d - 1); } public static int F(int n) { var r = new Reader(Data); return Even(ref r, n) * 100 + r.Calls + r.Left; }", TestName = "Handed_InACircle")]
  [TestCase("private static int Go(ref Reader left, ref Reader right) { left.Read(2); right.Calls = left.Left; return right.Read(3); } public static int F(int n) { var a = new Reader(Data); var b = new Reader(Data); b.Read(4); return Go(right: ref b, left: ref a) * 1000 + a.Left + b.Calls + n; }", TestName = "Handed_Two")]
  [TestCase("private static int Go(int a, ref Reader r, int b = 5) => a * 100 + r.Read(2) * 10 + b; public static int F(int n) { var r = new Reader(Data); return Go(r.Read(3), ref r) + Go(r.Read(1), ref r, r.Read(2)) + Go(b: 1, r: ref r, a: n); }", TestName = "Handed_ArgumentsMoveIt")]
  [TestCase("private static bool Try(ref Reader r, out int value) { value = r.Left; if (value < 8) return false; value = r.Read(8); return true; } public static int F(int n) { var r = new Reader(Data); r.Read(n + 1); var sum = 0; while (Try(ref r, out var v)) sum += v; return sum; }", TestName = "Handed_BesideAnOut")]
  [TestCase("private static void Add(ref int x, ref Reader r) => x += r.Read(3); public static int F(int n) { var r = new Reader(Data); Add(ref n, ref r); Add(ref n, ref r); return n; }", TestName = "Handed_BesideARef")]
  [TestCase("private static int Go(ref Reader r) => 4; public static int F(int n) { var r = new Reader(Data); return Go(ref r) + r.Read(2) + r.Calls + n; }", TestName = "Handed_AndNotUsed")]
  [TestCase("private static int Go(ref Reader r) => r.Read(3); private static int Go(ref Reader r, int n) => r.Read(n); private static int Go(int n) => n; public static int F(int n) { var r = new Reader(Data); return Go(ref r) * 100 + Go(ref r, 2) * 10 + Go(n); }", TestName = "Handed_ToOverloads")]
  [TestCase("private static T Go<T>(ref Reader r, T value) => r.Left > 3 ? value : throw new InvalidOperationException(); public static int F(int n) { var r = new Reader(Data); return Go(ref r, n) + (int)Go(ref r, 4L) + r.Read(2) + r.Calls; }", TestName = "Handed_ToAGenericMethod")]
  [TestCase("private static int Go(ref Reader a, ref Reader a_b, int a_pos) => a.Read(2) * 100 + a_b.Read(3) + a_pos; private ref struct Two { public int c; public int b_c; } private static int Both(ref Two a, ref Two a_b) => ++a.b_c * 10 + ++a_b.c + a.c; public static int F(int n) { var r = new Reader(Data); var s = new Reader(Data); var b = new Two(); var c = new Two(); b.c = n; c.b_c = n; return Go(ref r, ref s, n) + Both(ref b, ref c) + b.b_c + b.c + c.b_c + c.c + r.Left + s.Left; }", TestName = "Handed_NamesThatMeet")]
  [TestCase("public static int F(int n) { var r = new Reader(Data); return Go(ref r) + Go(ref r) + n; static int Go(ref Reader bits) { return bits.Read(3) + bits.Left; } }", TestName = "Handed_ToALocalFunction")]
  [TestCase("private sealed class Table { private readonly int[] _all = [5, 6, 7, 8]; private int _hits; public int Next(ref Reader r) { ++this._hits; return this.At(ref r) * 10 + this._hits; } private int At(ref Reader r) => this._all[r.Read(2)]; public int Go(int n) { var r = new Reader(Data); return this.Next(ref r) * 100 + Next(ref r) + r.Left + n; } public static int Two(ref Reader r) => r.Read(2); } public static int F(int n) { var r = new Reader(Data); return new Table().Go(n) * 100 + Table.Two(ref r); }", TestName = "Handed_ToAMethodOfAClass")]
  [TestCase("private struct Head { public int A; public int B; public static Head Parse(ref Reader r) { var h = new Head(); h.A = r.Read(3); h.B = r.Read(4); return h; } } public static int F(int n) { var r = new Reader(Data); var h = Head.Parse(ref r); return h.A * 100 + h.B + n; }", TestName = "Handed_ToAStructThatIsRead")]
  [TestCase("private ref struct Outer(int n) { private int _n = n; private int r_pos = 2; public int Go(ref Reader r) { _n += r.Read(2); _n += r_pos++; return Own(ref this) + r_pos; } private static int Own(ref Outer o) => ++o._n; } public static int F(int n) { var r = new Reader(Data); var o = new Outer(n); return o.Go(ref r) * 100 + o.Go(ref r); }", TestName = "Handed_ToAnotherCursor")]
  [TestCase("private static int Go(ref Reader r) { var r_pos = 7; var bits = new Reader(Data); bits.Read(3); return r_pos * 100 + r.Read(3) * 10 + bits.Read(2); } public static int F(int n) { var r = new Reader(Data); return Go(ref r) + n; }", TestName = "Handed_NamesAreFree")]
  [TestCase("private static int Go(ref Reader r) => r.Read(20); public static int F(int n) { var r = new Reader(Data); return Go(ref r) + Go(ref r) + n; }", TestName = "Handed_AndTraps")]
  [TestCase("private ref struct Pair { public int A; public int B; public void Turn() { (this.A, B) = (B + 1, this.A); } } private static void Go(ref Pair p) { (p.A, p.B) = (p.B, p.A); p.Turn(); } public static int F(int n) { var p = new Pair(); p.A = n; p.B = 7; Go(ref p); return p.A * 100 + p.B; }", TestName = "Handed_AndWrittenAsATuple")]
  [TestCase("private static int Go(ref readonly Reader r) => r.Left; public static int F(int n) { var r = new Reader(Data); r.Read(1); return Go(in r) + n; }", TestName = "Handed_RefReadonly")]
  public void Cursor_IsHandedOver(string members) => AgreesWithDotNet(Reader + members);

  /// <summary>Test design 3: a public method keeps its place in the module, with the fields as its parameters.</summary>
  [Test]
  public void PublicMethod_TakesTheFields() {
    var module = AgreesWithDotNet("public ref struct At { public int Value; } public static int Next(ref At at, int by = 2) => at.Value += by; public static int F(int n) { var at = new At(); at.Value = n; return Next(ref at) * 100 + at.Value; }");
    Assert.Multiple(() => {
      Assert.That(Parameters(module, "Next"), Is.EqualTo(new[] { ("by", IrLocalMode.Value), ("at_Value", IrLocalMode.Ref) }));
      Assert.That(module.Functions.Single(function => function.Name == "Next").Defaults, Is.Empty);
    });
  }

  /// <summary>Test design 3: a method with a parameter passed by reference of a class nothing outside sees is a function, also where it is public.</summary>
  [TestCase("private sealed class C { private int _k = 3; public void Add(ref int x) => x += this._k; public int Go(int n) { Add(ref n); this.Add(ref n); return n; } public static void Set(out int x) => x = 5; } public static int F(int n) { C.Set(out var five); return new C().Go(n) * five; }")]
  public void PublicMethod_OfAHiddenClass(string members) => AgreesWithDotNet(members);

  /// <summary>Test design 4: what stays refused.</summary>
  [TestCase("private static int G(Reader r) => r.Left; public static int F(int n) { var r = new Reader(Data); return G(r); }", "the ref struct Reader as a value")]
  [TestCase("private static void G(out Reader r) => r = new Reader(Data); public static int F(int n) => n;", "the ref struct Reader as a value")]
  [TestCase("private static int G(in Reader r) => r.Read(2); public static int F(int n) { var r = new Reader(Data); return G(in r); }", "a member that writes the ref struct Reader, called on a parameter that is only read")]
  [TestCase("private static int G(ref Reader a, ref Reader b) => a.Read(1) + b.Read(1); public static int F(int n) { var r = new Reader(Data); return G(ref r, ref r); }", "the ref struct Reader passed by reference twice in one call")]
  [TestCase("private static int G(ref Reader a, ref int b) => a.Calls + ++b; public static int F(int n) { var r = new Reader(Data); return G(ref r, ref r.Calls); }", "the ref struct Reader passed by reference twice in one call")]
  [TestCase("private static int G(in Reader a) => a.Left; public static int F(int n) => G(new Reader(Data));", "a member of the ref struct Reader that is in no variable")]
  [TestCase("private ref struct S { private int _n; public int Go(ref S other) => ++_n + ++other._n; } public static int F(int n) { var s = new S(); return s.Go(ref s); }", "the ref struct S passed by reference to a member of it")]
  [TestCase("private ref struct S { public ReadOnlySpan<byte> V; } private static void G(ref S s) => s.V = s.V[1..]; public static int F(int n) => n;", "the function G, which writes the field V of the type readonly span<u8>")]
  [TestCase("private ref struct S { public ReadOnlySpan<byte> V; } public static int F(int n) { var s = new S(); G(ref s); return n; static void G(ref S s) => s.V = s.V[1..]; }", "the function G, which writes the field V of the type readonly span<u8>")]
  [TestCase("private static void G(ref Reader r) => r = new Reader(Data); public static int F(int n) => n;", "the ref struct Reader as a value")]
  [TestCase("private struct Head { public int V; public Head(ref Reader r) { this.V = r.Read(2); } } private static int G(ref Reader r) { var h = new Head(ref r); return h.V; } public static int F(int n) { var r = new Reader(Data); return G(ref r) + r.Left; }", "the ref struct Reader passed to a constructor")]
  [TestCase("private sealed class Head { public int V; public Head(ref Reader r) { this.V = r.Read(2); } } private static int G(ref Reader r) { var h = new Head(ref r); return h.V; } public static int F(int n) { var r = new Reader(Data); return G(ref r) + r.Left; }", "a ref argument")]
  public void Handing_IsRefused(string members, string construct) => IsRefused(Reader + members, construct);

  /// <summary>Test design 5: the other modifiers of a parameter stay what they are.</summary>
  [TestCase("private static int G(params ReadOnlySpan<int> a) => a.Length; public static int F(int n) => n;", "params")]
  public void OtherModifier_IsRefused(string members, string construct) => IsRefused(members, construct);

  /// <summary>Test design 5: <c>scoped</c> says nothing about what runs.</summary>
  [TestCase("private static int G(scoped ReadOnlySpan<int> a, int i) => a[i]; public static int F(int n) => G([4, 5], n) + G([], n);")]
  [TestCase("private static int Sum(scoped ReadOnlySpan<int> a, scoped Span<int> b) { var s = 0; foreach (var x in a) s += x; b[0] = s; return s + b.Length; } public static int F(int n) { Span<int> b = stackalloc int[2]; return Sum([n, 2, 3], b) * 100 + b[0]; }")]
  [TestCase("private static void Add(scoped ref int x, scoped in int y) => x += y; public static int F(int n) { Add(ref n, 3); return n; }")]
  [TestCase("public static int F(int n) { Span<int> b = stackalloc int[2]; Put(b, n); return b[1]; static void Put(scoped Span<int> to, int v) => to[1] = v * 2; }")]
  [TestCase("private ref struct S(scoped ReadOnlySpan<int> a) { public int N = a.Length; public int Go(scoped ReadOnlySpan<int> b) => N * 10 + b[0]; } public static int F(int n) { var s = new S([1, 2]); return s.Go([n]); }")]
  [TestCase("private sealed class C { private readonly int _n; public C(scoped ReadOnlySpan<int> a) => _n = a[0]; public int Go(scoped ReadOnlySpan<int> b) => _n + b[0]; } public static int F(int n) => new C([n]).Go([4]);")]
  [TestCase("private static int Go(scoped ref Reader r) => r.Read(3); public static int F(int n) { var r = new Reader(Data); return Go(ref r) * 10 + Go(ref r) + n; }")]
  public void Scoped_SaysNothing(string members) => AgreesWithDotNet((members.Contains("Reader", StringComparison.Ordinal) ? Reader : "") + members);

}
