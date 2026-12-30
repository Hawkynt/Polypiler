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
/// Structs that write themselves or are passed by reference and never leave the variable they are made in (#3988),
/// held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpStackedStructTests {

  private const string Reader = """
    private struct Reader {
      private readonly byte[] _data;
      private int _pos;
      public int Calls;
      public const int Unit = 8;
      public static int Bytes(int bits) => (bits + 7) / Unit;
      public Reader(byte[] data) { this._data = data; _pos = 0; this.Calls = 0; }
      public readonly int Left => this._data.Length * Unit - this._pos;
      public int Bit() {
        if (this.Left <= 0)
          throw new InvalidOperationException("end");
        ++this.Calls;
        var bit = this._data[this._pos >> 3] >> (7 - (this._pos & 7)) & 1;
        this._pos++;
        return bit;
      }
      public int Read(int count) { var value = 0; while (count-- > 0) value = value << 1 | Bit(); return value; }
    }
    private static readonly byte[] Data = [0xA5, 0x3C, 0x7E, 0x11];
    """;

  private static readonly int[] _arguments = [-1, 0, 1, 2, 3, 9, 40];

  private static string Source(string members) => $"using System; using System.Collections.Generic; using System.Threading.Tasks; public static class Snippet {{ {members} }}";

  private static IrModule AgreesWithDotNet(string members) {
    var source = Source(members);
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

  /// <summary>Test design 1: a reader is a variable per field, and a function takes the fields it uses, by reference those it writes.</summary>
  [Test]
  public void Reader_IsAVariablePerField() {
    var module = AgreesWithDotNet(Reader + """
      private static int Code(ref Reader bits, int width) => bits.Read(width) + 1;
      private static int Look(in Reader bits) => bits.Left;
      public static int F(int n) { var bits = new Reader(Data); return Code(ref bits, n) * 100 + Look(in bits) * 10 + Look(bits) + bits.Calls + Reader.Bytes(n); }
      """);
    Assert.Multiple(() => {
      Assert.That(module.Types, Is.Empty);
      Assert.That(module.Functions.Single(function => function.Name == "Code").Parameters.Select(parameter => (parameter.Name, parameter.Mode)),
        Is.EqualTo(new[] { ("width", IrLocalMode.Value), ("bits_data", IrLocalMode.Value), ("bits_pos", IrLocalMode.Ref), ("bits_Calls", IrLocalMode.Ref) }));
    });
  }

  /// <summary>Test design 2 and 4: every form of the struct and of its uses, a trap behind a write among them.</summary>
  [TestCase("private struct W { private readonly byte[] _to; private int _at; private int _held; private int _bits; public W(byte[] to) => _to = to; public void Put(int value, int count) { _held |= value << _bits; _bits += count; while (_bits >= 8) { _to[_at++] = (byte)_held; _held >>= 8; _bits -= 8; } } public int End() { if (_bits > 0) _to[_at++] = (byte)_held; return _at; } } public static int F(int n) { var to = new byte[8]; var w = new W(to); for (var i = 0; i < n; ++i) w.Put(i & 7, 3); var end = w.End(); return end * 1000 + to[0] + to[1]; }", TestName = "Stacked_WriterTrapsBehindItsWrites")]
  [TestCase("private struct S(int n) { private int _k = n * 2; public int Next() => ++n * 10 + _k--; } public static int F(int n) { var s = new S(n); return s.Next() * 100 + s.Next(); }", TestName = "Stacked_PrimaryConstructor")]
  [TestCase("private struct S { private int _n; public int Next => ++_n; public int Two { get { _n += 2; return _n; } } } public static int F(int n) { S s = new(); return s.Next * 100 + s.Two * 10 + s.Next + n; }", TestName = "Stacked_GetterThatWrites")]
  [TestCase("private struct S { public int A; public int B; public void Turn() { (this.A, B) = (B + 1, this.A); } } public static int F(int n) { var s = new S(); s.A = n; s.B = 7; s.Turn(); return s.A * 100 + s.B; }", TestName = "Stacked_TupleOfFields")]
  [TestCase("private struct S { public int A; } private static void Up(ref S s, int by) => s.A += by; public static int F(int n) { var s = new S(); Up(ref s, n); Up(ref s, 2); return s.A; }", TestName = "Stacked_WrittenByAFunctionOnly")]
  [TestCase("private struct S { public int A; public S(int a) { A = a; } } private static int Get(ref readonly S s) => s.A; public static int F(int n) { var s = new S(n); return Get(in s); }", TestName = "Stacked_ReadByReferenceOnly")]
  [TestCase("private static int Go(int a, ref Reader r, int b) => a * 100 + r.Read(2) * 10 + b; public static int F(int n) { var r = new Reader(Data); var q = new Reader(Data); q.Bit(); return Go(r.Read(3), ref r, r.Read(1)) + Go(a: n, r: ref r, b: q.Bit()) + q.Left; }", TestName = "Stacked_ArgumentsMoveIt")]
  [TestCase("private sealed class C { private int _sum; public int Go(int n) { for (var i = 0; i < 3; ++i) { var r = new Reader(Data); this._sum += this.Of(ref r) + r.Read(n); } return this._sum; } private int Of(ref Reader r) => r.Bit() + this._sum; } public static int F(int n) => new C().Go(n);", TestName = "Stacked_InALoopOfAClass")]
  [TestCase("public static int F(int n) { var r = new Snippet.Reader(Data); return Go(ref r) + Go(ref r) + n; static int Go(ref Reader bits) => bits.Read(3) + bits.Left; }", TestName = "Stacked_ToALocalFunction")]
  [TestCase("private struct S { private int _n; public int Go() => Own(ref this) + this.Own(); private static int Own(ref S s) => ++s._n; private int Own() => _n *= 3; } public static int F(int n) { var s = new S(); s.Go(); return s.Go() + n; }", TestName = "Stacked_HandsItselfOn")]
  [TestCase("public static int F(int n) { Func<int, int> f = k => { var r = new Reader(Data); return r.Read(k & 7) + r.Left; }; return f(n); }", TestName = "Stacked_InsideALambda")]
  [TestCase("private struct S { public int A { get; private set; } public int B { get; } public S(int a) { this.A = a; B = 2; } public int Next() => A += B; } public static int F(int n) { var s = new S(n); return s.Next() + s.A * 10; }", TestName = "Stacked_AutomaticProperties")]
  [TestCase("internal struct S { private int _n; public int Next() => ++_n; } private ref struct T { private int _n; public int Next() => --_n; } private sealed class C { public int S = 4; } public static int F(int n) { var s = new S(); var t = new T(); return s.Next() * 10 + t.Next() + new C().S + n; }", TestName = "Stacked_BesideARefStructAndANamesake")]
  public void Struct_IsACursor(string members) => Assert.That(AgreesWithDotNet(Reader + members).Types.OfType<IrStructType>().Select(type => type.Name), Has.None.EqualTo("Reader").And.None.EqualTo("S").And.None.EqualTo("W"));

  /// <summary>Test design 3: a struct that nothing writes and nothing takes by reference is a struct as before.</summary>
  [Test]
  public void StructThatIsOnlyRead_StaysAStruct()
    => Assert.That(AgreesWithDotNet("private struct S { public int A; public S(int a) { A = a; } public int Twice() => A * 2; } public static int F(int n) { var s = new S(n); return s.Twice(); }").Types, Has.Count.EqualTo(1));

  /// <summary>Test design 3: a struct that writes an object it holds does not write itself.</summary>
  [Test]
  public void StructThatWritesAnObject_StaysAStruct()
    => Assert.That(AgreesWithDotNet("private sealed class C { public int V; } private struct S { public int A; public int Put(C c) { c.V = A; return ++c.V; } } public static int F(int n) { var s = new S { A = n }; return s.Put(new C()); }").Types.OfType<IrStructType>().Count(), Is.EqualTo(1));

  /// <summary>Test design 5: a constructor with a parameter passed by reference, and a readonly struct taken by reference.</summary>
  [TestCase("private struct S { public int V; public S(in int v) { V = v; } public int Next() => ++V; } public static int F(int n) { var s = new S(n); return s.Next(); }", "a constructor parameter with a modifier")]
  [TestCase("private readonly struct S { public readonly int V; public S(int v) { V = v; } } private static int G(in S s) => s.V; public static int F(int n) { var s = new S(n); return G(in s); }", "in")]
  public void Form_IsRefused(string members, string construct) => IsRefused(members, construct);

  /// <summary>Test design 5: a struct that writes itself and is used in any way a cursor cannot be is refused as before.</summary>
  [TestCase("var r = new S(); var copy = r; return copy.Next();", "", TestName = "Refused_Copied")]
  [TestCase("var r = new S(); r = new S(); return r.Next();", "", TestName = "Refused_Assigned")]
  [TestCase("S r = default; return r.Next();", "", TestName = "Refused_Default")]
  [TestCase("S r = new(), q = new(); return r.Next() + q.Next();", "", TestName = "Refused_TwoInOneDeclaration")]
  [TestCase("var r = new S { V = n }; return r.Next();", "", TestName = "Refused_ObjectInitializer")]
  [TestCase("return new S().Next();", "", TestName = "Refused_InNoVariable")]
  [TestCase("var r = new S(); return G(r);", "private static int G(S s) => s.Next();", TestName = "Refused_ByValue")]
  [TestCase("G(out var r); return r.Next();", "private static void G(out S s) => s = new S();", TestName = "Refused_Out")]
  [TestCase("var r = new S(); G(ref r); return r.Next();", "private static void G<T>(ref T s) { }", TestName = "Refused_AsATypeArgument")]
  [TestCase("var r = G(); return r.Next();", "private static S G() => new S();", TestName = "Refused_Returned")]
  [TestCase("var a = new S[2]; return a[1].Next();", "", TestName = "Refused_InAnArray")]
  [TestCase("var c = new C(); return c.Kept.Next();", "private sealed class C { public S Kept; }", TestName = "Refused_InAField")]
  [TestCase("var r = new S(); Func<int> f = () => r.Next(); return f() + r.V;", "", TestName = "Refused_InALambda")]
  [TestCase("var r = new S(); return G() + r.V; int G() => r.Next();", "", TestName = "Refused_InALocalFunction")]
  [TestCase("var r = new S(); Func<int> f = r.Next; return f();", "", TestName = "Refused_AsADelegate")]
  [TestCase("var r = new S(); return r.ToString().Length + r.Next();", "", TestName = "Refused_MemberOfObject")]
  [TestCase("var sum = 0; for (var r = new S(); r.Next() < n;) ++sum; return sum;", "", TestName = "Refused_InTheHeadOfAFor")]
  [TestCase("var r = new S(); return nameof(r.Next).Length + r.Next();", "", TestName = "Refused_NameOfAMethod")]
  [TestCase("var r = new S(); return string.Concat(r, 1).Length + r.Next();", "", TestName = "Refused_HandedToTheLibrary")]
  [TestCase("foreach (var x in G()) n += x; return n;", "private static IEnumerable<int> G() { var r = new S(); yield return r.Next(); }", TestName = "Refused_InAnIterator")]
  [TestCase("return n;", "private static async Task<int> G() { var r = new S(); await Task.Yield(); return r.Next(); }", TestName = "Refused_InAnAsyncMethod")]
  public void Use_IsRefused(string body, string members)
    => IsRefused($"private struct S {{ public int V; public int Next() => ++V; }} {members} public static int F(int n) {{ {body} }}", "the method Next of a struct, which writes the struct");

  /// <summary>Test design 5: declarations no cursor has.</summary>
  [TestCase("public struct S { public int V; public int Next() => ++V; }", TestName = "Refused_Public")]
  [TestCase("private struct S { public int V; public S() : this(3) { } public S(int v) { V = v; } public int Next() => ++V; }", TestName = "Refused_ConstructorThatCallsAnother")]
  [TestCase("private struct S { public int V; public S() { V = 1; V += 2; } public int Next() => ++V; }", TestName = "Refused_ConstructorThatComputes")]
  [TestCase("private struct S { public int V; public S() { var v = 2; V = v; } public int Next() => ++V; }", TestName = "Refused_ConstructorWithAVariable")]
  [TestCase("private struct S { public static int Made; public int V; public S() { Made = 1; V = 2; } public int Next() => ++V; }", TestName = "Refused_ConstructorThatWritesAStaticField")]
  [TestCase("private struct S { public int V; public S() { this[0] = 1; } public int this[int i] { get => V; set => V = value; } public int Next() => ++V; }", TestName = "Refused_Indexer")]
  [TestCase("private struct S { public int[] V; public S() { V = new int[1]; V[0] = 4; } private int _n; public int Next() => ++_n; }", TestName = "Refused_ConstructorThatFillsAnArray")]
  [TestCase("private struct S { public int V; public static S operator +(S a, int b) => a; public int Next() => ++V; }", TestName = "Refused_Operator")]
  [TestCase("private record struct S { public int V; public int Next() => ++V; }", TestName = "Refused_Record")]
  [TestCase("private interface I { int Next(); } private struct S : I { public int V; public int Next() => ++V; }", TestName = "Refused_Interface")]
  public void Declaration_IsRefused(string declaration)
    => IsRefused($"{declaration} public static int F(int n) {{ var s = new S(); return s.Next() + n; }}", "the method Next of a struct, which writes the struct");

  /// <summary>Test design 5: messages name a struct as what it is.</summary>
  [TestCase("private static int G(in Reader r) => r.Read(2); public static int F(int n) { var r = new Reader(Data); return G(in r); }", "a member that writes the struct Reader, called on a parameter that is only read")]
  [TestCase("private static int G(ref Reader a, ref Reader b) => a.Read(1) + b.Read(1); public static int F(int n) { var r = new Reader(Data); return G(ref r, ref r); }", "the struct Reader passed by reference twice in one call")]
  [TestCase("private struct S { private int _a; private int _b; public S(int a) { _b = _a + a; _a = a; } public int Next() => ++_a + _b; } public static int F(int n) { var s = new S(n); return s.Next(); }", "a constructor of a struct that reads a field before it gives it a value")]
  [TestCase("private struct P { public int X; } private struct S { private P _p; public int Next() => ++_p.X; } public static int F(int n) { var s = new S(); s.Next(); return s.Next() + n; }", "the method Next of a struct, which writes the field _p of the type P")]
  public void Message_NamesTheStruct(string members, string construct) => IsRefused(Reader + members, construct);

  private static void IsRefused(string members, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", Source(members));
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

}
