using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>Stream</c> and <c>MemoryStream</c> as classes the module declares (#3950), against the C# compiler's
/// build of the same source, which uses the streams of .NET.
/// </summary>
[TestFixture]
public sealed class CSharpStreamClassTests {

  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Caveats, Does.Contain(CSharpFrontend.MemoryStream));
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>A function that folds what the body notes, and which exception ended it, into one number.</summary>
  private static string Source(string body) => $$"""
    using System;
    using System.IO;
    public static class Snippet {
      static int _h;
      static void T(long v) { _h = unchecked(_h * 31 + (int)(v ^ v >> 32)); }
      static void Dump(MemoryStream s) { T(s.Length); T(s.Position); foreach (var b in s.ToArray()) T(b); }
      static MemoryStream Of(byte[] a) { var s = new MemoryStream(); s.Write(a, 0, a.Length); s.Position = 0; return s; }
      static void G(byte[] a, int n) { {{body}} }
      public static int F(int n) {
        _h = 17;
        try {
          G([4, 5, 6, 250], n);
        } catch (NotSupportedException) {
          T(-2);
        } catch (ArgumentOutOfRangeException) {
          T(-3);
        } catch (EndOfStreamException) {
          T(-4);
        }
        return _h;
      }
    }
    """;

  /// <summary>Test design 1: a stream that one function writes and another reads.</summary>
  [TestCase("var s = Of(a); Put(s, n); s.Position = 0; Sum(s); static void Put(Stream o, int v) { o.WriteByte((byte)v); o.Write([1, 2]); } static void Sum(Stream i) { for (int b; (b = i.ReadByte()) >= 0; ) T(b); }")]
  [TestCase("Stream s = new MemoryStream(a); T(s.ReadByte()); T(s.Position); MemoryStream m = new(); s.CopyTo(m); Dump(m);"), TestCase("MemoryStream s = null; if (n > 0) s = Of(a); T(s == null ? 1 : 2); if (s != null) Dump(s);")]
  [TestCase("using (Stream s = Of(a)) { T(s.ReadByte()); } using var o = Of(a); T(o.Length); using (o) T(o.ReadByte()); using (Of(a)) T(1);")]
  public void Stream_IsWrittenAndRead(string body) => AgreesWithDotNet(body, 0, 1);

  /// <summary>Test design 2: reads that end before, at and behind the end.</summary>
  [TestCase("var s = Of(a); s.Position = n; T(s.ReadByte()); T(s.Position); T(s.ReadByte()); T(s.Position);"), TestCase("var s = Of(a); s.Position = n; var b = new byte[3]; T(s.Read(b, 0, 3)); T(s.Read(b)); foreach (var x in b) T(x); T(s.Position);")]
  [TestCase("var s = Of(a); var b = new byte[6]; T(s.Read(b, 1, n)); T(s.Read(b, 6, 0)); foreach (var x in b) T(x);"), TestCase("var s = Of(a); Span<byte> b = stackalloc byte[n]; s.ReadExactly(b); T(s.Position); foreach (var x in b) T(x);")]
  [TestCase("var s = Of(a); var b = new byte[6]; try { s.ReadExactly(b, 1, n); } finally { T(s.Position); foreach (var x in b) T(x); }")]
  [TestCase("var s = Of(a); var b = new byte[6]; T(s.ReadAtLeast(b, n, throwOnEndOfStream: false)); T(s.Position); T(s.ReadAtLeast(b, 1, false)); T(s.ReadAtLeast(b, 0));"), TestCase("var s = Of(a); var b = new byte[6]; T(s.ReadAtLeast(b.AsSpan(1), n)); T(s.Position);")]
  public void Read_EndsAtTheEnd(string body) => AgreesWithDotNet(body, 0, 1, 3, 4, 5, 6);

  /// <summary>Test design 2: a part that does not lie in its array.</summary>
  [TestCase("var s = Of(a); T(s.Read(new byte[4], n, 2));"), TestCase("var s = Of(a); T(s.Read(new byte[4], 2, n));"), TestCase("var s = Of(a); s.Write(a, n, 2); Dump(s);"), TestCase("var s = Of(a); s.ReadExactly(new byte[4], n, 3); Dump(s);"), TestCase("var s = Of(a); T(s.ReadAtLeast(new byte[2], n)); Dump(s);")]
  public void Part_LiesInItsArray(string body) => AgreesWithDotNet(body, -1, 0, 1, 2, 3, 4, 5);

  /// <summary>Test design 2: writes over the end, beyond the capacity and behind the end, which leaves zeros.</summary>
  [TestCase("var s = Of(a); s.Position = n; s.WriteByte(9); Dump(s); s.Write([1, 2, 3]); Dump(s);"), TestCase("var s = Of(a); s.Position = n; s.Write([]); Dump(s);"), TestCase("var s = new MemoryStream(n); s.WriteByte(1); for (var i = 0; i < 5; i++) s.Write(a); Dump(s);")]
  [TestCase("var s = Of(a); s.Position = 2; s.Write(s.ToArray()); s.Position = n * 100; s.WriteByte(7); T(s.Length); Dump(s);"), TestCase("var s = Of(a); s.SetLength(1); s.Position = n; s.WriteByte(7); Dump(s);")]
  public void Write_Extends(string body) => AgreesWithDotNet(body, 0, 1, 3, 4, 5, 6);

  /// <summary>Test design 3: a length that cuts the stream, or adds zeros where bytes were cut.</summary>
  [TestCase("var s = Of(a); s.Position = 3; s.SetLength(n); Dump(s); s.SetLength(6); Dump(s);"), TestCase("var s = new MemoryStream(a); s.Position = 2; s.SetLength(n); Dump(s);"), TestCase("var s = new MemoryStream(a, false); s.SetLength(n);")]
  public void SetLength_CutsAndExtends(string body) => AgreesWithDotNet(body, -1, 0, 2, 3, 4, 5, 300);

  /// <summary>Test design 3: each origin, on both sides of the ends.</summary>
  [TestCase("var s = Of(a); T(s.Seek(n, SeekOrigin.Begin)); T(s.ReadByte());", 0, 3, 4, 9), TestCase("var s = Of(a); s.Position = 2; T(s.Seek(n, SeekOrigin.Current)); T(s.ReadByte());", -2, -1, 0, 1, 2, 9), TestCase("var s = Of(a); T(s.Seek(n, SeekOrigin.End)); T(s.ReadByte());", -4, -1, 0, 3)]
  [TestCase("var s = Of(a); try { s.Seek(0, (SeekOrigin)n); } catch (ArgumentException) { T(5); } T(s.Position);", -1, 0, 1, 2, 3)]
  public void Seek_MovesThePosition(string body, params int[] numbers) => AgreesWithDotNet(body, numbers);

  /// <summary>Test design 3: the position set, stepped and added to, up to the longest stream .NET has.</summary>
  [TestCase("var s = Of(a); s.Position = n; T(s.Position); s.Position += 2; T(s.Position);", -1, 0, 1, 4, 7), TestCase("var s = Of(a); s.Position++; ++s.Position; T(s.Position); s.Position--; T(s.Position);", 0), TestCase("var s = Of(a); s.Position = 2147483647L + n; T(s.Position); T(s.ReadByte());", -1, 0, 1)]
  [TestCase("var s = Of(a); T(s.Seek(2147483647L + n, SeekOrigin.Begin));", -1, 0, 1), TestCase("var s = Of(a); s.SetLength(2147483648L + n);", 0, 1)]
  public void Position_IsSet(string body, params int[] numbers) => AgreesWithDotNet(body, numbers);

  /// <summary>Test design 3: each way to write the position asks for the classes on its own; one that is only read leaves the list of bytes.</summary>
  [TestCase("s.Position = 1;", true), TestCase("s.Position -= 1;", true), TestCase("s.Position++;", true), TestCase("s.Position--;", true), TestCase("++s.Position;", true), TestCase("--s.Position;", true)]
  [TestCase("(s.Position, r) = (1, 5);", true), TestCase("s = new MemoryStream { Position = 2 };", true)]
  [TestCase("r = s.Position;", false), TestCase("r = -s.Position;", false), TestCase("r = s.Position!;", false), TestCase("r = Math.Max(s.Position, 1);", false), TestCase("(r, _) = (s.Position, 1);", false), TestCase("r = s.Position + 1;", false)]
  public void Position_AsksForTheClassesWhereItIsWritten(string body, bool classes) {
    var source = $$"""
      using System;
      using System.IO;
      public static class Snippet {
        public static long F(int n) { var s = new MemoryStream(); long r = n; s.WriteByte(7); s.WriteByte(8); {{body}} s.WriteByte(9); foreach (var b in s.ToArray()) r = r * 31 + b; return r; }
      }
      """;
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Caveats.Contains(CSharpFrontend.MemoryStream), Is.EqualTo(classes));
    var call = new PrototypeCall("F", [3]);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)));
  }

  /// <summary>Test design 3 and 4: a stream over an array writes into it and does not grow; a read-only one is not written.</summary>
  [TestCase("var s = new MemoryStream(a); s.Position = n; s.WriteByte(77); T(a[3]); s.Write([1]); Dump(s);"), TestCase("var s = new MemoryStream(a, true); s.Position = 1; s.Write(a, 0, n); foreach (var b in a) T(b); Dump(s);"), TestCase("var s = new MemoryStream(a, writable: false); T(s.ReadByte()); s.WriteByte(1);")]
  [TestCase("var s = new MemoryStream(a, n > 2); T(s.CanRead ? 1 : 0); T(s.CanSeek ? 1 : 0); T(s.CanWrite ? 1 : 0); s.Write([]); T(6);"), TestCase("var s = new MemoryStream([], n > 2); T(s.ReadByte()); Dump(s);"), TestCase("var s = new MemoryStream(-n); T(s.Length); T(s.ReadByte());"), TestCase("var s = new MemoryStream(a.Length); T(s.ReadByte()); T(Of(a).Length);")]
  public void Array_IsTheStreamsOwn(string body) => AgreesWithDotNet(body, 0, 2, 3, 4);

  /// <summary>Test design 3 and 4: what is left is copied, and only to a stream that can be written.</summary>
  [TestCase("var s = Of(a); s.Position = n; var o = Of([8]); s.CopyTo(o); Dump(o); Dump(s); s.CopyTo(o); Dump(o);"), TestCase("var s = Of(a); s.Position = n; s.CopyTo(new MemoryStream(a, false)); Dump(s);"), TestCase("var s = Of(a); s.Position = n; s.CopyTo(s); Dump(s);")]
  [TestCase("var s = Of(a); var o = new MemoryStream(); s.CopyTo(o, n - 1); Dump(o);"), TestCase("var s = Of(a); s.Position = n; var o = Of([8]); s.WriteTo(o); Dump(o); Dump(s); s.WriteTo(new MemoryStream(a));")]
  public void Copy_TakesWhatIsLeft(string body) => AgreesWithDotNet(body, 0, 1, 2, 4, 5);

  /// <summary>Test design 4: where .NET throws <c>IOException</c>, which the IR has not, the module throws <c>NotSupportedException</c>, as its caveat says.</summary>
  [TestCase("s.Seek(-1, SeekOrigin.Begin);"), TestCase("s.Seek(-5, SeekOrigin.End);"), TestCase("s.Position = int.MaxValue; s.WriteByte(1);")]
  public void IOException_IsNotSupportedException(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", Source($"var s = Of(a); try {{ {body} }} catch (NotSupportedException) {{ T(n); }}"));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [5])), Does.Contain((17 * 31 + 5).ToString()));
  }

  /// <summary>Test design 5: a module has the members its source uses, and those they need, and no others.</summary>
  [Test]
  public void Members_AreThoseUsed() {
    var module = AgreesWithDotNet("var s = Of(a); s.Position = n; T(s.ReadByte());", 1);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    foreach (var used in new[] { "class Stream", "class MemoryStream : Stream", "ToArray()", "ReadByte()", "void Grow(", "void Write(" })
      Assert.That(text, Does.Contain(used));
    foreach (var unused in new[] { "SetLength", "CopyTo(Stream", "Seek", "ReadAtLeast", "CanWrite", "WriteTo", "MemoryStream(byte[]", "MemoryStream(int" })
      Assert.That(text, Does.Not.Contain(unused));
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 5: a class of the source that is disposable beside a stream, which it holds.</summary>
  [Test]
  public void Disposable_BesideAStream() {
    var source = Source("using var r = new Reader(Of(a)); T(r.Next()); T(r.Next()); using (var o = new Reader(new MemoryStream(a))) T(o.Next());")
      + " public sealed class Reader(Stream input) : IDisposable { private readonly Stream _input = input ?? throw new ArgumentNullException(nameof(input)); public int Next() => this._input.ReadByte(); public void Dispose() { this._input.Dispose(); this._input.Close(); this._input.Flush(); } }";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var call = new PrototypeCall("F", [1]);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)));
  }

  /// <summary>Test design 6: what the classes do not have is refused as a use of the class of .NET.</summary>
  [TestCase("Stream s = Stream.Null; T(s.ReadByte());", "System.IO.Stream"), TestCase("Stream s = Of(a); s.ReadAsync(a, 0, 1);", "System.IO.Stream"), TestCase("Stream s = Of(a); T(new BinaryReader(s).ReadByte());", "System.IO.Stream"), TestCase("Stream s = File.OpenRead(\"x\");", "System.IO.Stream")]
  [TestCase("Stream s = Of(a); IDisposable d = s; d.Dispose();", "System.IDisposable"), TestCase("Stream s = Of(a); object o = s;", "object"), TestCase("Stream s = n > 0 ? new MemoryStream(n) : Of(a); T(s.ReadByte());", "new MemoryStream(int) with a capacity that may be negative"), TestCase("Stream s = new Counting(); } sealed class Counting : Stream { public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => true; public override long Length => 1; public override long Position { get; set; } public override void Flush() { } public override int Read(byte[] b, int o, int c) => 0; public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { } public override void Write(byte[] b, int o, int c) { }", "System.IO.Stream")]
  public void OtherUses_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.File), Is.All.EqualTo("Snippet.cs"));
  }

  /// <summary>Test design 6: a class of the source with the name of one the module declares.</summary>
  [Test]
  public void SecondStream_IsRefused() {
    var result = CSharpFrontend.Import("Snippet.cs", "namespace Own; public sealed class MemoryStream { public int A; public int Of(System.IO.Stream s) => s.ReadByte(); }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a second type named MemoryStream"));
  }

}
