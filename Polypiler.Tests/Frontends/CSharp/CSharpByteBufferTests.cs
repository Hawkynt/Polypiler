using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// A <c>MemoryStream</c> a method writes its output to (#3055): what it holds in the end, what it throws
/// and in which order it evaluates, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpByteBufferTests {

  /// <summary>Holds the bytes <c>G</c> gives and the count of calls against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string body) => $$"""
    using System;
    using System.IO;
    public static class Snippet {
      static readonly byte[] Table = { 7, 8, 9 };
      static int _calls;
      static int N(int n) { _calls++; return n; }
      static byte Throws(int n) { _calls++; if (n > 1) throw new InvalidOperationException("no"); return (byte)n; }
      {{(body.Contains("Keep(") ? "static void Keep(MemoryStream s) { }" : body.Contains("Kept") ? "static readonly MemoryStream Kept = new MemoryStream();" : "")}}
      static byte[] G(byte[] a, int n) { {{body}} }
      public static string F(int n) { _calls = 0; var a = new byte[] { 1, 2, 3, 250 }; var s = ""; try { foreach (var x in G(a, n)) s += " " + x; } catch (ArgumentOutOfRangeException) { s = "range"; } catch (InvalidOperationException) { s = "invalid"; } return s + " " + _calls; }
    }
    """;

  /// <summary>Test design 1: each way to declare the stream, each with and without a <c>using</c>.</summary>
  [TestCase("using var m = new MemoryStream(); m.WriteByte((byte)n); return m.ToArray();"), TestCase("using MemoryStream m = new(); m.WriteByte(5); return m.ToArray();"), TestCase("var m = new MemoryStream(); return m.ToArray();")]
  [TestCase("using (var m = new MemoryStream()) { m.WriteByte(1); if (n > 0) return m.ToArray(); } return a;"), TestCase("using (MemoryStream m = new(), o = (new MemoryStream(4))) { m.WriteByte(1); o.Write(a); m.WriteTo(o); return o.ToArray(); }")]
  [TestCase("byte[] r = null; for (var i = 0; i < n; i++) { using var m = new MemoryStream(); m.WriteByte((byte)i); r = m.ToArray(); } return n == 0 ? a : r;"), TestCase("using var m = new MemoryStream(); int Twice(int x) => x * 2; m.WriteByte((byte)Twice(n)); return m.ToArray();"), TestCase("switch (n) { case 0: var m = new MemoryStream(); m.WriteByte(3); return m.ToArray(); default: return a; }")]
  [TestCase("using var m = new MemoryStream(); using var o = new MemoryStream(); o.Write(a); o.WriteTo(m); m.WriteTo(m); return m.ToArray();")]
  public void Stream_HoldsWhatWasWritten(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 2: each kind of source of a write.</summary>
  [TestCase("m.Write(a);"), TestCase("m.Write((a));"), TestCase("m.Write(Table);"), TestCase("m.Write(a, 1, 2);"), TestCase("m.Write(Table, n, 1);"), TestCase("ReadOnlySpan<byte> s = a; m.Write(s); m.Write(s[1..]); m.Write(s.Slice(n, 1));"), TestCase("Span<byte> s = stackalloc byte[4]; s[1] = 9; m.Write(s);")]
  [TestCase("m.Write(a.AsSpan(n).ToArray());"), TestCase("m.Write(new byte[n]);"), TestCase("m.Write([1, (byte)n, a[3]]);"), TestCase("m.Write(new byte[] { 4, a[n] });"), TestCase("m.Write([]);"), TestCase("m.Write([4]); m.Write(m.ToArray()); m.Write(m.ToArray(), 1, 1);")]
  public void Write_AppendsTheSource(string body) => AgreesWithDotNet($"using var m = new MemoryStream(); m.WriteByte(6); {body} m.WriteByte(5); return m.ToArray();", 0, 1, 2);

  /// <summary>Test design 2: an array that is <c>null</c> traps, as it does wherever the IR makes a view of it; .NET writes nothing.</summary>
  [TestCase("m.Write(none);"), TestCase("m.Write(none, 0, 0);")]
  public void Null_Traps(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", Source($"byte[] none = null; var m = new MemoryStream(); {body} return m.ToArray();"));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [0])), Does.Contain("null reference"));
  }

  /// <summary>Test design 3: a part that ends at the end of its array, is empty, or does not lie in it, of which nothing is written.</summary>
  [TestCase("m.Write(a, n, 2);"), TestCase("m.Write(a, 2, n);"), TestCase("m.Write(a, 4, n);"), TestCase("m.Write(a.AsSpan(n, 2));")]
  public void Part_IsWrittenWholeOrNotAtAll(string body)
    => AgreesWithDotNet($"using var m = new MemoryStream(); try {{ {body} }} catch (ArgumentOutOfRangeException) {{ m.WriteByte(99); }} return m.ToArray();", -1, 0, 1, 2, 3, 4, 5, int.MaxValue, int.MinValue);

  /// <summary>Test design 3: a byte is what C# converts it to, at the ends of the type.</summary>
  [TestCase("m.WriteByte((byte)n);"), TestCase("m.WriteByte((byte)(n >> 8 | 1));"), TestCase("m.WriteByte(unchecked((byte)-n));"), TestCase("m.WriteByte(a[3]);")]
  public void Byte_IsWritten(string body) => AgreesWithDotNet($"using var m = new MemoryStream(); {body} return m.ToArray();", -1, 0, 127, 128, 255, 256);

  /// <summary>Test design 3: a capacity below zero throws, any other is nothing.</summary>
  [TestCase("n"), TestCase("n + 1"), TestCase("a.Length"), TestCase("16"), TestCase("N(n)"), TestCase("n++")]
  public void Capacity_IsChecked(string capacity) => AgreesWithDotNet($"using var m = new MemoryStream({capacity}); m.WriteByte((byte)n); return m.ToArray();", -2, -1, 0, 1);

  /// <summary>Test design 4: the length and the position, which are of the type <c>long</c>.</summary>
  [TestCase("var x = m.Length; m.Write(a); m.WriteByte((byte)(x * 10 + m.Length));"), TestCase("while (m.Position < n + 3) m.WriteByte(1);"), TestCase("if ((m.Length & 1) != 0) m.WriteByte(0);"), TestCase("var start = (int)m.Position; m.Write(a, 0, n); m.WriteByte((byte)(m.Position - start));")]
  [TestCase("var x = 0L; x = m.Length; x += m.Position; m.WriteByte((byte)x);"), TestCase("var r = new byte[(int)m.Length + 1]; r[0] = 4; m.Write(r);"), TestCase("m.WriteByte((byte)-m.Position);")]
  public void Length_IsThePosition(string body) => AgreesWithDotNet($"using var m = new MemoryStream(); m.WriteByte(6); {body} return m.ToArray();", 0, 1, 3);

  /// <summary>Test design 5: what a write takes is evaluated once, in order, and before anything is written.</summary>
  [TestCase("var i = 0; m.WriteByte(a[i++]); m.WriteByte(a[i++]);"), TestCase("m.Write(a, N(1), N(n));"), TestCase("m.Write([4, Throws(n), (byte)m.Length]);"), TestCase("m.WriteByte(Throws(n));"), TestCase("m.Write([Throws(n)]);")]
  public void Arguments_AreEvaluatedOnce(string body) => AgreesWithDotNet($"var m = new MemoryStream(); try {{ {body} }} catch (InvalidOperationException) {{ }} return m.ToArray();", 0, 1, 2);

  /// <summary>Test design 6: functions that write to a stream no <c>using</c> ends.</summary>
  [TestCase("var m = new MemoryStream(); Action<int> put = x => m.WriteByte((byte)x); put(n); put(3); return m.ToArray();"), TestCase("var m = new MemoryStream(); void Put(int x) { m.WriteByte((byte)x); m.Write(a, 0, x); } Put(n); Put(1); return m.ToArray();")]
  [TestCase("var m = new MemoryStream(); Action put = () => m.Write(a); put(); put(); return m.ToArray();"), TestCase("byte[] Made(int x) { using var m = new MemoryStream(); m.WriteByte((byte)x); return m.ToArray(); } return Made(n);"), TestCase("Func<int, byte[]> made = x => { using var m = new MemoryStream(); m.WriteByte((byte)x); return m.ToArray(); }; return made(n);")]
  public void Functions_Write(string body) => AgreesWithDotNet(body, 0, 2);

  /// <summary>Test design 7: the C# written back compiles, holds a list and no stream, and computes the same.</summary>
  [Test]
  public void WrittenBack_IsAList() {
    var module = AgreesWithDotNet("using var m = new MemoryStream(a.Length); m.WriteByte(1); m.Write(a, 1, n); return m.ToArray();", 0, 2);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("List<byte>").And.Not.Contain("MemoryStream").And.Not.Contain("using ("));
    var call = new PrototypeCall("F", [2]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 8: a stream that is anything but a buffer is refused by what it is used for.</summary>
  [TestCase("var m = new MemoryStream(); m.Position = 0; return m.ToArray();", "MemoryStream.Position set or stepped"), TestCase("var m = new MemoryStream(); m.Position++; return m.ToArray();", "MemoryStream.Position set or stepped"), TestCase("var m = new MemoryStream(); --m.Position; return m.ToArray();", "MemoryStream.Position set or stepped")]
  [TestCase("var m = new MemoryStream(); m.Position += 2; return m.ToArray();", "MemoryStream.Position set or stepped"), TestCase("var m = new MemoryStream(); long x; (m.Position, x) = (1, 2); return m.ToArray();", ""), TestCase("var m = new MemoryStream(); return m.GetBuffer();", "MemoryStream.GetBuffer"), TestCase("var m = new MemoryStream(); m.SetLength(3); return m.ToArray();", "MemoryStream.SetLength")]
  [TestCase("var m = new MemoryStream(); m.Dispose(); return m.ToArray();", "MemoryStream.Dispose"), TestCase("var m = new MemoryStream(); m.ReadByte(); return m.ToArray();", "MemoryStream.ReadByte"), TestCase("var m = new MemoryStream(a); return m.ToArray();", "a MemoryStream over an array"), TestCase("var m = new MemoryStream { Capacity = 9 }; return m.ToArray();", "not created where it is declared")]
  [TestCase("MemoryStream m; m = new MemoryStream(); return m.ToArray();", "not created where it is declared"), TestCase("var m = n > 0 ? new MemoryStream() : null; return a;", "not created where it is declared"), TestCase("var m = new MemoryStream(); var o = m; return o.ToArray();", "handed on, assigned or captured whole"), TestCase("var m = new MemoryStream(); m = null; return a;", "handed on, assigned or captured whole")]
  [TestCase("var m = new MemoryStream(); m?.WriteByte(1); return a;", "handed on, assigned or captured whole"), TestCase("var m = new MemoryStream(); using (m) { } return a;", "handed on, assigned or captured whole"), TestCase("var m = new MemoryStream(); m.CopyTo(m); return a;", "MemoryStream.CopyTo"), TestCase("var m = new MemoryStream(); m.WriteTo(Stream.Null); return a;", "MemoryStream.WriteTo of a stream that is no buffer of the method")]
  [TestCase("var m = new MemoryStream(); m.Write(buffer: a, count: 1, offset: 0); return a;", "MemoryStream.Write with named arguments"), TestCase("var m = new MemoryStream(); Action<byte> put = m.WriteByte; return a;", "MemoryStream.WriteByte")]
  [TestCase("using var m = new MemoryStream(); Action put = () => m.WriteByte(1); return a;", "a MemoryStream of a using inside a function of its own"), TestCase("using var m = new MemoryStream(); void Put() { m.WriteByte(1); } Put(); return a;", "a MemoryStream of a using inside a function of its own"), TestCase("Stream m = new MemoryStream(); m.WriteByte(1); return a;", "System.IO.Stream")]
  [TestCase("var m = new MemoryStream(); Keep(m); return a;", "handed on, assigned or captured whole"), TestCase("var m = new MemoryStream(); Console.Out.Write(m); return a;", "handed on, assigned or captured whole"), TestCase("var m = new MemoryStream(); var w = new BinaryWriter(m); return a;", "handed on, assigned or captured whole"), TestCase("var m = new MemoryStream(); var t = (m, 1); return a;", "handed on, assigned or captured whole")]
  [TestCase("var m = new MemoryStream(); if (m == null) return null; return a;", "handed on, assigned or captured whole"), TestCase("Action<int> put = Write; put(n); return a; static void Write(int x) { var m = new MemoryStream(); m.Position = x; }", "MemoryStream.Position set or stepped"), TestCase("Kept.WriteByte(1); Kept.Write(a); return Kept.ToArray();", "MemoryStream")]
  [TestCase("return new MemoryStream().ToArray();", "MemoryStream"), TestCase("var m = new MemoryStream(); m.Write([1, .. a]); return a;", "a spread in a collection expression"), TestCase("var m = new MemoryStream(); m.WriteAsync(a, 0, 1); return a;", "MemoryStream.WriteAsync")]
  public void OtherUses_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
