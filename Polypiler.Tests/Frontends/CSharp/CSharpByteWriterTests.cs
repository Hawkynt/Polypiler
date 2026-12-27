using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// The writers of <c>BitConverter</c>, <c>GetBytes(value)</c> and <c>TryWriteBytes(span, value)</c> (#3156): the bytes,
/// what a span that is too short gives, and the order of evaluation, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpByteWriterTests {

  private static string Source(string body) => $$"""
    using System;
    using System.IO;
    using System.Collections.Generic;
    public static class Snippet {
      static readonly byte[] State = { 9, 9, 9, 9, 9, 9, 9, 9 };
      static int _calls;
      static int N(int n) { _calls = _calls * 10 + 1; return n; }
      static byte[] Made(byte[] a) { _calls = _calls * 10 + 2; return a; }
      static string G(byte[] a, int n) { {{body}} }
      static string Hex(byte[] a) { var s = ""; foreach (var x in a) s += x + ","; return s; }
      public static string F(int n) {
        _calls = 0;
        for (var i = 0; i < State.Length; ++i) State[i] = 9;
        var a = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        var s = "";
        try { s = G(a, n); } catch (ArgumentOutOfRangeException) { s = "range"; } catch (DivideByZeroException) { s = "zero"; }
        return s + " " + _calls + ":" + Hex(a) + ":" + Hex(State);
      }
    }
    """;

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

  private static List<string> Writers(IrModule module) => [.. module.Functions.Select(function => function.Name).Where(name => name.StartsWith("GetBytesOf", System.StringComparison.Ordinal) || name.StartsWith("TryWrite", System.StringComparison.Ordinal))];

  /// <summary>Test design 1 and 2: the bytes of a value of each type, at the edges of the type.</summary>
  [TestCase("n > 0", "Boolean"), TestCase("(char)n", "Char"), TestCase("(short)n", "Int16"), TestCase("(ushort)n", "UInt16"), TestCase("n", "Int32"), TestCase("(uint)n", "UInt32")]
  [TestCase("n * 4294967311L", "Int64"), TestCase("(ulong)(n * 4294967311L)", "UInt64"), TestCase("n / 3f", "Single"), TestCase("n / 3d", "Double")]
  public void Value_HasTheBytesOfDotNet(string value, string type) {
    int[] numbers = [0, 1, -1, 255, 256, 0x01020304, 32767, 32768, 65535, int.MinValue, int.MaxValue];
    Assert.That(Writers(AgreesWithDotNet($"return Hex(BitConverter.GetBytes({value}));", numbers)), Is.EqualTo(new[] { "GetBytesOf" + type }));
    Assert.That(Writers(AgreesWithDotNet($"return \"\" + BitConverter.TryWriteBytes(a, {value});", numbers)), Is.EqualTo(new[] { "TryWrite" + type }));
  }

  /// <summary>Test design 3: a span shorter than, as long as and longer than the value; what does not fit is not written.</summary>
  [TestCase("return \"\" + BitConverter.TryWriteBytes(a.AsSpan(n), 0x0A0B0C0D);")]
  [TestCase("return \"\" + BitConverter.TryWriteBytes(a.AsSpan(1, n), 0x0A0B0C0D);")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(n), 0x0A0B0C0D); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(0, n), 0x0A0B0C0D0E0FUL); return \"\";")]
  [TestCase("Span<byte> s = a; if (!BitConverter.TryWriteBytes(s[n..], (ushort)n)) return \"short\"; return \"written\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(n), n > 3); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(n, 2), 'x'); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(new byte[3], n); BitConverter.TryWriteBytes(default, n); return \"\";")]
  [TestCase("var t = new byte[n < 0 ? 0 : n]; BitConverter.TryWriteBytes(t, n); return Hex(t);")]
  public void SpanThatIsTooShort_IsNotWritten(string body) => Assert.That(Writers(AgreesWithDotNet(body, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, -1)), Is.Not.Empty);

  /// <summary>Test design 4: a span that is long enough by its form is written by the store alone.</summary>
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(4, 4), n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(4, 6), n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan()[..4], n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan()[2..10], n / 2d); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan().Slice(3, 2), (short)n); return \"\";")]
  [TestCase("var t = new byte[16]; BitConverter.TryWriteBytes(t, n); BitConverter.TryWriteBytes(t.AsSpan(), n); BitConverter.TryWriteBytes(t.AsSpan(8), (long)n); BitConverter.TryWriteBytes(t.AsSpan(12), n); return Hex(t);")]
  [TestCase("Span<byte> t = stackalloc byte[4]; BitConverter.TryWriteBytes(t, n); return Hex(t.ToArray());")]
  public void SpanThatIsLongEnough_IsStoredTo(string body) => Assert.That(Writers(AgreesWithDotNet(body, 0, 1, -1, 0x01020304)), Is.Empty);

  /// <summary>Test design 3 and 4: a form that is one element short, or tells nothing, keeps the test of the length.</summary>
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(4, 3), n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan()[1..4], n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan()[..^7], n); return \"\";")]
  [TestCase("var k = 7; BitConverter.TryWriteBytes(a.AsSpan()[k..10], n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan()[7..], n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan().Slice(3, 3), n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan().Slice(7), n); return \"\";")]
  [TestCase("var t = new byte[16]; BitConverter.TryWriteBytes(t.AsSpan(13), n); return Hex(t);")]
  [TestCase("var t = new byte[16]; if (n > 0) t = new byte[2]; BitConverter.TryWriteBytes(t, n); return Hex(t);")]
  [TestCase("var t = new byte[3]; BitConverter.TryWriteBytes(t, n); return Hex(t);")]
  [TestCase("Span<byte> t = stackalloc byte[3]; BitConverter.TryWriteBytes(t, n); return Hex(t.ToArray());")]
  public void SpanOfAnotherForm_IsTested(string body) => Assert.That(Writers(AgreesWithDotNet(body, 0, 1, -1, 0x01020304)), Has.Count.EqualTo(1));

  /// <summary>Test design 5: the span is made, then the value evaluated, each once.</summary>
  [TestCase("return \"\" + BitConverter.TryWriteBytes(Made(a).AsSpan(N(n)), N(n));")]
  [TestCase("BitConverter.TryWriteBytes(Made(a).AsSpan(N(n)), N(n)); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(Made(a).AsSpan(N(n), 4), N(n)); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(n), 12 / n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(n, 4), 12 / n); return \"\";")]
  [TestCase("BitConverter.TryWriteBytes(a.AsSpan(n++), n); return \"\" + n;")]
  [TestCase("return Hex(BitConverter.GetBytes(N(n))) + Hex(BitConverter.GetBytes(12 / n));")]
  public void Operands_AreEvaluatedOnce(string body) => AgreesWithDotNet(body, 0, 1, 3, 6, 7, 10, 11, -1);

  /// <summary>Test design 4: a <c>static readonly</c> array that is written is state of the module, not a table.</summary>
  [TestCase("BitConverter.TryWriteBytes(State, n); return \"\";"), TestCase("BitConverter.TryWriteBytes(State.AsSpan(4, 4), n); return \"\";"), TestCase("return \"\" + BitConverter.TryWriteBytes((State), n);")]
  public void ReadOnlyArray_IsState(string body) => Assert.That(AgreesWithDotNet(body, 0, 0x01020304).Globals.Select(global => global.Name), Has.Member("State"));

  /// <summary>Test design 1: the array is one like any other: copied from, written to a buffer, appended to a list.</summary>
  [TestCase("BitConverter.GetBytes(n).CopyTo(a, 2); return \"\";")]
  [TestCase("BitConverter.GetBytes((long)n).AsSpan(0, 3).CopyTo(a.AsSpan(1)); return \"\";")]
  [TestCase("var m = new MemoryStream(); m.Write(BitConverter.GetBytes(n)); m.WriteByte(7); return Hex(m.ToArray());")]
  [TestCase("var l = new List<byte>(); l.AddRange(BitConverter.GetBytes((short)n)); l.AddRange(BitConverter.GetBytes((short)5)); return Hex(l.ToArray());")]
  [TestCase("byte[] t = [1, .. BitConverter.GetBytes(n), 2]; return Hex(t);")]
  [TestCase("var t = BitConverter.GetBytes(n); t[1] ^= 5; return Hex(t);")]
  public void Bytes_AreAnArray(string body) => Assert.That(Writers(AgreesWithDotNet(body, 0, -1, 0x01020304)), Has.Count.EqualTo(1));

  /// <summary>Test design 6: the C# written for the newest and the oldest profile compiles.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void GeneratedCSharp_Compiles(string profile) {
    var target = CSharpProfile.Parse(profile);
    var module = AgreesWithDotNet("BitConverter.TryWriteBytes(a.AsSpan(n), n); BitConverter.TryWriteBytes(a.AsSpan(0, 4), n); return Hex(BitConverter.GetBytes(n / 3d));", 5);
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>Test design 7: the types without a function are refused by name.</summary>
  [TestCase("return Hex(BitConverter.GetBytes((Half)n));", "BitConverter.GetBytes"), TestCase("return Hex(BitConverter.GetBytes((Int128)n));", "BitConverter.GetBytes")]
  [TestCase("return \"\" + BitConverter.TryWriteBytes(a, (Half)n);", "BitConverter.TryWriteBytes"), TestCase("BitConverter.TryWriteBytes(a, (UInt128)n); return \"\";", "BitConverter.TryWriteBytes"), TestCase("return BitConverter.ToString(a);", "BitConverter.ToString")]
  public void OtherTypes_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
