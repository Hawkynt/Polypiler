using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// A <c>MemoryStream</c> that collects output and is held by more than one variable (#3948): a parameter, a
/// field, a result, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpHeldBufferTests {

  private static IrModule AgreesWithDotNet(string members, string body, params int[] numbers) {
    var source = Source(members, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>A class that keeps its output in a field, beside the static class with the function that is called.</summary>
  private static string Source(string members, string body) => $$"""
    using System;
    using System.IO;
    public static class Snippet {
      static int _calls;
      static int N(int n) { _calls++; return n; }
      static byte Throws(int n) { _calls++; if (n > 1) throw new InvalidOperationException("no"); return (byte)n; }
      static void Put(MemoryStream m, int n) { m.WriteByte((byte)n); if (n > 0) m.Write([1, (byte)(n + 1)]); }
      static MemoryStream Made(int n) { var m = new MemoryStream(); m.WriteByte((byte)n); return m; }
      static byte[] G(byte[] a, int n) { {{body}} }
      public static int F(int n) {
        var r = 17;
        _calls = 0;
        foreach (var b in G([4, 5, 6, 250], n)) r = r * 31 + b;
        return r * 31 + _calls;
      }
    }
    public sealed class Writer {
      {{members}}
    }
    """;

  /// <summary>Test design 1: the places a stream can be held in.</summary>
  [TestCase("var m = new MemoryStream(); Put(m, n); Put(m, 3); return m.ToArray();"), TestCase("using var m = new MemoryStream(); Put(m, n); m.WriteByte(9); return m.ToArray();"), TestCase("using (var m = new MemoryStream()) { Put(m, n); return m.ToArray(); }")]
  [TestCase("var m = Made(n); m.WriteByte(8); return m.ToArray();"), TestCase("return Made(n).ToArray();"), TestCase("using var m = Made(n); m.WriteByte(2); return m.ToArray();"), TestCase("return new MemoryStream().ToArray();"), TestCase("Put(new MemoryStream(), n); return a;")]
  [TestCase("MemoryStream m; m = new MemoryStream(); m.Write(a, 0, n); return m.ToArray();"), TestCase("var m = new MemoryStream(); var o = m; o.WriteByte(1); m.WriteByte(2); return o.ToArray();"), TestCase("var m = new MemoryStream(); m.WriteByte(1); m = new MemoryStream(); m.WriteByte(2); return m.ToArray();")]
  [TestCase("var x = new MemoryStream(); var y = new MemoryStream(); var m = n > 0 ? x : y; m.WriteByte(7); y.WriteByte(1); return y.ToArray();"), TestCase("var m = new MemoryStream(); var o = Made(n); o.WriteTo(m); Made(2).WriteTo(m); m.WriteTo(o); return o.ToArray();")]
  public void Stream_IsHeld(string body) => AgreesWithDotNet("", body, 0, 1, 2);

  /// <summary>Test design 1 and 3: a stream in a field or a property, with each member.</summary>
  [TestCase("private readonly MemoryStream _out = new();"), TestCase("private readonly MemoryStream _out = new(16);"), TestCase("private readonly MemoryStream _out; public Writer() { this._out = new MemoryStream(); }"), TestCase("private MemoryStream _out { get; } = new();")]
  public void Field_CollectsTheOutput(string field) {
    var module = AgreesWithDotNet(field + """
       private int _acc;
      public long Length => this._out.Length;
      public void Put(int b) { this._acc = this._acc * 2 + b; this._out.WriteByte((byte)this._acc); }
      public void PutAll(byte[] a, int n) { _out.Write(a, 0, n); _out.Write(a.AsSpan(n)); _out.Write([(byte)n, 2]); _out.Flush(); }
      public void Join(Writer other) { other._out.WriteTo(this._out); this._acc += (int)this._out.Position; }
      public byte[] Finish() => this._out.ToArray();
      """, "var w = new Writer(); w.Put(n); w.PutAll(a, n); var o = new Writer(); o.Put(3); o.Join(w); w.Put((int)o.Length); w.Join(w); w.Put(0); return w.Finish();", 0, 1, 4);
    Assert.That(module.Caveats, Is.Empty);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("List<byte>").And.Not.Contain("MemoryStream"));
  }

  /// <summary>Test design 2: a capacity below zero throws, wherever the stream is made.</summary>
  [TestCase("var m = Sized(n); m.WriteByte(1); return m.ToArray(); MemoryStream Sized(int c) { return new MemoryStream(c); }"), TestCase("Put(new MemoryStream(n), 1); return a;"), TestCase("var m = Made(1); m = new MemoryStream(N(n)); return m.ToArray();")]
  public void Capacity_IsChecked(string body) => AgreesWithDotNet("", $"try {{ {body} }} catch (ArgumentOutOfRangeException) {{ return [99]; }}", -1, 0, 1);

  /// <summary>Test design 2: a part that does not lie in its array writes nothing.</summary>
  [Test]
  public void Part_IsWrittenWholeOrNotAtAll()
    => AgreesWithDotNet("", "var m = new MemoryStream(); try { Part(m, a, n); } catch (ArgumentOutOfRangeException) { m.WriteByte(99); } return m.ToArray(); static void Part(MemoryStream m, byte[] a, int n) { m.Write(a, n, 2); }", -1, 0, 2, 3, 4, 5);

  /// <summary>Test design 3: the stream is evaluated before what is written to it, and only once.</summary>
  [TestCase("var m = new MemoryStream(); var o = new MemoryStream(); var k = m; k.Write([1, (byte)(k = o).Length, 3]); k.WriteByte(4); return m.ToArray();"), TestCase("var m = Made(1); var k = m; k.WriteByte((byte)(k = Made(5)).Length); return m.ToArray();"), TestCase("var m = new MemoryStream(); var k = m; k.Write(a, 0, (k = Made(n)).Length > 1 ? 1 : 2); return m.ToArray();")]
  [TestCase("Made(N(n)).Write(a, 0, N(1)); return a;"), TestCase("Made(N(n)).Flush(); return a;"), TestCase("Made(N(n)).WriteByte((byte)N(3)); return a;"), TestCase("return [(byte)Made(N(n)).Length, (byte)Made(3).Position];")]
  public void Stream_IsEvaluatedFirst(string body) => AgreesWithDotNet("", body, 0, 2);

  /// <summary>Test design 3: a stream disposed by a call, or by a <c>using</c> while others hold it, gives its bytes, and the module says that .NET would refuse a write.</summary>
  [TestCase("var m = Made(n); m.Dispose(); return m.ToArray();", true), TestCase("var m = Made(n); m.Close(); return m.ToArray();", true), TestCase("using var m = new MemoryStream(); Put(m, n); return m.ToArray();", true), TestCase("using (var m = Made(n)) return m.ToArray();", true), TestCase("var m = Made(n); using (m) { m.WriteByte(1); } return m.ToArray();", true), TestCase("using (Made(n)) { } return a;", true)]
  [TestCase("using var m = new MemoryStream(); m.WriteByte(1); m.Flush(); return m.ToArray();", false), TestCase("using MemoryStream m = new(), o = new(); m.WriteByte(1); m.WriteTo(o); return o.ToArray();", false), TestCase("var m = Made(n); m.Flush(); return m.ToArray();", false)]
  public void Disposed_IsACaveat(string body, bool isCaveat)
    => Assert.That(AgreesWithDotNet("", body, 0, 1).Caveats, isCaveat ? Is.EqualTo(new[] { CSharpFrontend.DisposedStream }) : Is.Empty);

  /// <summary>Test design 3: a class that disposes the stream it keeps.</summary>
  [Test]
  public void Dispose_OfAKeptStream_IsNothing() {
    var source = "using System; using System.IO; public sealed class Coder : IDisposable { private readonly MemoryStream _out = new(); public void Put(int b) { this._out.WriteByte((byte)b); } public byte[] Finish() => this._out.ToArray(); public void Dispose() => this._out.Dispose(); }";
    var module = PrototypeFixture.Import("Coder.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Caveats, Is.EqualTo(new[] { CSharpFrontend.DisposedStream }));
  }

  /// <summary>Test design 4: what was written before an exception stays.</summary>
  [Test]
  public void Exception_KeepsWhatWasWritten()
    => AgreesWithDotNet("", "var m = new MemoryStream(); try { Two(m, n); } catch (InvalidOperationException) { m.WriteByte(77); } return m.ToArray(); static void Two(MemoryStream m, int n) { m.WriteByte(1); m.WriteByte(Throws(n)); }", 0, 1, 2);

  /// <summary>Test design 5: what a stream that only collects output cannot be.</summary>
  [TestCase("private readonly MemoryStream _out = new(); public void Rewind() { this._out.Position = 0; }", "MemoryStream.Position set or stepped"), TestCase("private readonly MemoryStream _out = new(); public void Rewind() { this._out.Position -= 1; }", "MemoryStream.Position set or stepped"), TestCase("private readonly MemoryStream _out = new(); public int Read() => this._out.ReadByte();", "MemoryStream.ReadByte")]
  [TestCase("private readonly MemoryStream _out = new([1, 2]);", "a MemoryStream over an array"), TestCase("private readonly MemoryStream _out = new() { Capacity = 3 };", "a MemoryStream with an object initializer"), TestCase("private readonly Stream _out = new MemoryStream();", "System.IO.Stream")]
  [TestCase("public static void Copy(MemoryStream m, Stream s) { m.WriteTo(s); }", "System.IO.Stream"), TestCase("public static Stream Plain(MemoryStream m) => m;", "System.IO.Stream"), TestCase("private MemoryStream? _out; public void Start() { this._out = null; }", "NullLiteralExpression")]
  public void OtherUses_AreRefusedByName(string members, string message) {
    // With a member the classes of a module's own streams have not (#3950), a stream is a buffer or nothing.
    var result = CSharpFrontend.Import("Snippet.cs", Source(members + " public static byte[] Raw(MemoryStream m) => m.GetBuffer();", "return a;"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
