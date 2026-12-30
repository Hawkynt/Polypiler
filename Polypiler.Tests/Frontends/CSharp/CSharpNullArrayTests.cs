using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Views of arrays that may be null (#4427, #3129), which .NET makes empty: what the module computes, interpreted and
/// written back as C#, against the C# compiler's build of the same source, and where no test for null is added.
/// </summary>
[TestFixture]
public sealed class CSharpNullArrayTests {

  private const string Helpers = "static byte[]? Pick(int n) => n > 0 ? new byte[] { 1, 2, (byte)n, 7, 8 } : null; static int Sum(ReadOnlySpan<byte> v) { var s = v.Length; foreach (var b in v) s = s * 31 + b; return s; }";

  private static string Snippet(string types, string members)
    => $"using System; using System.Buffers.Binary; using System.Collections.Generic; using System.Runtime.InteropServices;\n#nullable enable annotations\n#pragma warning disable CS0169, CS0414, CS0649, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8619, CS8625\n{types} public static class Snippet {{ {Helpers} {members} }}";

  private static IrModule AgreesWithDotNet(string types, string members) {
    var source = Snippet(types, members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var argument in new[] { 0, 1, 2, 5, -3 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"written back: {call}");
    }

    return module;
  }

  /// <summary>The tests for null in a function of the module.</summary>
  private static int Tests(IrModule module, string function = "F") => IrTree.Nodes(module.Functions.Single(made => made.Name == function).Body).OfType<IrIsNull>().Count();

  /// <summary>Test design 1: the reproductions of the two issues.</summary>
  [TestCase("var a = Pick(n); return a.AsSpan().ToArray().Length;")]
  [TestCase("ReadOnlySpan<byte> v = Pick(n); return v.Length;")]
  [TestCase("var a = new byte[] { 4, 5 }; return Sum(n > 0 ? a : default);")]
  public void Array_ThatIsNull_IsViewedAsEmpty(string body) => AgreesWithDotNet("", $"public static int F(int n) {{ {body} }}");

  /// <summary>Test design 2: every way C# makes a view of an array.</summary>
  [TestCase("return Sum(Pick(n));")]
  [TestCase("return Sum(Pick(n).AsSpan());")]
  [TestCase("return Sum(MemoryExtensions.AsSpan(Pick(n)));")]
  [TestCase("return Sum((ReadOnlySpan<byte>)Pick(n));")]
  [TestCase("return Sum((Span<byte>)Pick(n));")]
  [TestCase("return Sum(new Span<byte>(Pick(n)));")]
  [TestCase("return Sum(new ReadOnlySpan<byte>(Pick(n)));")]
  [TestCase("return Sum(Pick(n).AsMemory().Span);")]
  [TestCase("ReadOnlyMemory<byte> m = Pick(n); return m.Length;")]
  [TestCase("return Pick(n).AsSpan().SequenceEqual(Pick(n - 1)) ? 1 : 0;")]
  [TestCase("return Pick(n).AsSpan().StartsWith(Pick(n - 1)) ? 1 : 0;")]
  [TestCase("return Pick(n).AsSpan().IndexOf((byte)2);")]
  [TestCase("var t = new byte[9]; Pick(n).CopyTo(t.AsSpan()); return Sum(t);")]
  [TestCase("var t = new byte[9]; Pick(n).AsSpan().CopyTo(t); return Sum(t);")]
  [TestCase("var a = Pick(n); a.AsSpan().Fill(3); a.AsSpan().Clear(); return Sum(a);")]
  [TestCase("return MemoryMarshal.Cast<byte, ushort>(new ReadOnlySpan<byte>(Pick(n))).Length;")]
  public void View_OfAnArray(string body) => AgreesWithDotNet("", $"public static int F(int n) {{ {body} }}");

  /// <summary>Test design 3: positions on, inside and outside of an array that is null and of one of five elements.</summary>
  [Test]
  public void View_AtPositions([Values("{0}", "{0}, 0", "{0}, 1", "{0}, 5", "{0}, 6")] string arguments, [Values(0, 1, 5, 6, -1)] int start, [Values("a.AsSpan({0})", "a.AsMemory({0}).Span")] string view)
    => AgreesWithDotNet("", $"public static int F(int n) {{ var a = Pick(n); try {{ return Sum({string.Format(view, string.Format(arguments, start))}); }} catch (ArgumentOutOfRangeException) {{ return -7; }} }}");

  /// <summary>Test design 3: a word read from an array that is null lies outside of it, as from one that is too short.</summary>
  [TestCase("BinaryPrimitives.ReadUInt16LittleEndian(a)")]
  [TestCase("BinaryPrimitives.ReadUInt16BigEndian(a.AsSpan())")]
  [TestCase("BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(3))")]
  [TestCase("BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(0, 2))")]
  public void Word_IsRead(string read)
    => AgreesWithDotNet("", $"public static int F(int n) {{ var a = Pick(n); try {{ return {read}; }} catch (Exception) {{ return -7; }} }}");

  /// <summary>Test design 4: where a null comes from and how it goes on.</summary>
  [TestCase("", "byte[]? a = null; if (n > 1) a = new byte[n]; return Sum(a);")]
  [TestCase("", "var a = default(byte[]); if (n > 1) a = new byte[n]; return Sum(a);")]
  [TestCase("class E { public byte[] Data; }", "var e = new E(); if (n > 1) e.Data = new byte[n]; return Sum(e.Data);")]
  [TestCase("class E { public byte[]? Data { get; set; } }", "var e = new E(); if (n > 1) e.Data = new byte[n]; return Sum(e.Data);")]
  [TestCase("class E { public readonly byte[] Data; public E(int n) { if (n > 1) Data = new byte[n]; } }", "return Sum(new E(n).Data);")]
  [TestCase("interface I { byte[]? Data { get; } } class E : I { public byte[]? Data { get; set; } }", "var e = new E(); if (n > 1) e.Data = new byte[n]; I i = e; return Sum(i.Data) + Sum(e.Data);")]
  [TestCase("class E { public byte[] Data = new byte[3]; }", "E? e = null; if (n > 1) e = new E(); return Sum(e?.Data);")]
  [TestCase("record R(byte[]? Data);", "return Sum(new R(Pick(n)).Data);")]
  [TestCase("class E { byte[] _d; public void Set(byte[] d) => _d = d; public int Get() => Snippet.All(_d.AsSpan(0, 0)); }", "var e = new E(); e.Set(Pick(n)); return e.Get();")]
  [TestCase("ref struct C { public byte[] Data; public int At; public int Next() => At++; }", "var c = new C(); if (n > 1) c.Data = new byte[n]; return Sum(c.Data) + c.Next();")]
  [TestCase("ref struct C { public byte[]? Data { get; set; } public int At; public int Next() => At++; }", "var c = new C(); if (n > 1) c.Data = new byte[n]; return Sum(c.Data) + c.Next();")]
  [TestCase("", "Func<int, byte[]?> f = k => Pick(k); return Sum(f(n));")]
  [TestCase("", "byte[]? Local(byte[]? a) => a; return Sum(Local(Pick(n)));")]
  [TestCase("", "return Sum(n switch { 0 => Pick(n), 1 => new byte[1], _ => Pick(5) });")]
  [TestCase("", "return Sum(Pick(n) ?? Pick(n + 1));")]
  [TestCase("", "Give(n, out var a); return Sum(a);")]
  [TestCase("", "var l = new List<byte[]?>(); l.Add(Pick(n)); return Sum(l[0]);")]
  [TestCase("", "var l = new List<byte[]?>(); l.Add(Pick(n)); var s = 0; foreach (var a in l) s += Sum(a); return s;")]
  [TestCase("", "var a = new byte[]?[] { Pick(n), Pick(n + 1) }; return Sum(a[0]) + Sum(a[1]);")]
  [TestCase("", "var (a, k) = (Pick(n), n); return Sum(a) + k;")]
  [TestCase("class Box<T>(T v) { public T Field = v; public T Value { get; } = v; public T Get() => Field; }", "var b = new Box<byte[]?>(Pick(n)); return Sum(b.Field) + Sum(b.Value) * 3 + Sum(b.Get()) * 5;")]
  [TestCase("static class G { public static T Same<T>(T v) => v; }", "return Sum(G.Same(Pick(n)));")]
  [TestCase("", "var l = new List<byte[]?> { Pick(n) }; return Sum(l[0]) + Sum(Again(l[0])) * 3 + Sum(new byte[2]) * 5; static byte[]? Again(byte[]? a) => a;")]
  public void Null_Arrives(string types, string body)
    => AgreesWithDotNet(types, $"public static int All(Span<byte> v) => v.Length + 1; static void Give(int n, out byte[]? a) {{ a = Pick(n); }} public static int F(int n) {{ {body} }}");

  /// <summary>Test design 5: a parameter stated as one that may be null is given by whoever calls the module.</summary>
  [TestCase("byte[]?", 1)]
  [TestCase("byte[]", 0)]
  public void Parameter_OfAPublicMethod(string type, int tests)
    => Assert.That(Tests(AgreesWithDotNet("", $"public static int G({type} a) => Sum(a); public static int F(int n) => G(new byte[] {{ 1, (byte)n }});"), "G"), Is.EqualTo(tests));

  /// <summary>Test design 5: nothing is added where no null can arrive, also beside one that can.</summary>
  [TestCase("var a = new byte[3]; a[0] = (byte)n; return Sum(a) + Sum(a.AsSpan(1));")]
  [TestCase("byte[]? b = null; var a = new byte[3]; return Sum(a) + (b == null ? 1 : 0);")]
  [TestCase("var l = new List<byte[]> { new byte[] { 1 } }; return Sum(l[0]) + n;")]
  public void Array_ThatIsThere_IsNotTested(string body) {
    var module = AgreesWithDotNet("", $"public static int F(int n) {{ {body} }}");
    Assert.That(IrTree.Nodes(module.Functions.Single(made => made.Name == "F").Body).OfType<IrConditional>().Where(choice => choice.Type.IsArray), Is.Empty);
  }

  /// <summary>Test design 5: a view of null is no place that keeps it, so the entry of the list is not tested.</summary>
  [Test]
  public void View_KeepsNoNull() {
    var module = AgreesWithDotNet("", "public static int F(int n) { ReadOnlySpan<byte> v = Pick(n); var l = new List<byte[]> { new byte[] { 1 } }; return Sum(v) + Sum(l[0]); }");
    Assert.That(Tests(module), Is.EqualTo(1));
  }

  /// <summary>Test design 5: the choice is between views, so a view that is returned is of no array the function made; a start with an effect runs once, behind the array.</summary>
  [TestCase("static ReadOnlySpan<byte> V(byte[] a, int n) => n < 2 ? a : default; public static int F(int n) => Sum(V(new byte[] { 1, 2 }, n));")]
  [TestCase("static ReadOnlySpan<byte> V(byte[] a, int n) => n < 2 ? null : (a); public static int F(int n) => Sum(V(new byte[] { 1, 2 }, n));")]
  [TestCase("sealed class E { byte[]? _late; byte[] Late() { if (_late == null) _late = new byte[3]; return _late!; } public Span<byte> V() => Late().AsSpan(1); } public static int F(int n) => Sum(new E().V()) + n;")]
  [TestCase("static Span<byte> V(byte[]? a, int n) => a.AsSpan(n, 0); public static int F(int n) => Sum(V(n > 1 ? new byte[n] : null, n > 1 ? 1 : 0));")]
  public void Choice_IsBetweenViews(string members) {
    var module = AgreesWithDotNet("", members);
    Assert.That(module.Functions.SelectMany(made => IrTree.Nodes(made.Body)).OfType<IrIntrinsic>().Where(made => made.Op == IrIntrinsicOp.ViewOf && made.Arguments[0] is IrConditional), Is.Empty);
  }

  /// <summary>Test design 5: a start that is no variable is evaluated once, whichever array it is of.</summary>
  [TestCase("static int _at; static int At() => _at++; public static int F(int n) { _at = 0; return Sum((n == 0 ? new byte[2] : Pick(n)).AsSpan(At())) * 10 + _at; }")]
  [TestCase("public static int F(int n) => Sum(Pick(n).AsSpan(n - n, n > 0 ? 2 : 0));")]
  public void Start_IsEvaluatedOnce(string members) => AgreesWithDotNet("", members);

  /// <summary>Test design 6: what .NET does not make a view of still throws for null.</summary>
  [TestCase("return Pick(n).Length;")]
  [TestCase("return Pick(n)[0];")]
  public void Null_StillThrows(string body) => AgreesWithDotNet("", $"public static int F(int n) {{ {body} }}");

}
