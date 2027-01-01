using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// Spans that need no view (#4573): a parameter that is only measured and read or written by index is
/// what its caller has, a loop over a whole span is one over its elements, and the class of a view is
/// written only with what the module can reach.
/// </summary>
[TestFixture]
public sealed class SimpleSpanEmissionTests {

  private static string Python(string members) {
    var translated = PythonFixtures.Translate("using System;\npublic static class Spans { " + members + " }", "Spans.cs");
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    return translated.Source!;
  }

  /// <summary>The signature and the documentation each use of a span parameter gives.</summary>
  private static IEnumerable<TestCaseData> Parameters() {
    yield return new TestCaseData("public static int F(ReadOnlySpan<byte> d) { var s = 0; foreach (var b in d) s += b; return s; }",
      "def f(d: bytes) -> int:\n    \"\"\"d: bytes, a bytearray, a list or a view of one.\"\"\"\n").SetName("Bytes_Walked");
    yield return new TestCaseData("public static int F(ReadOnlySpan<byte> d) => d.Length + d[0];",
      "def f(d: bytes) -> int:\n    \"\"\"d: bytes, a bytearray, a list or a view of one.\"\"\"\n").SetName("Bytes_MeasuredAndIndexed");
    yield return new TestCaseData("public static void F(Span<byte> d) { d[1] = 9; }",
      "def f(d: bytearray) -> None:\n    \"\"\"d: a bytearray, a list or a view of one, which is written to.\"\"\"\n").SetName("Bytes_Written");
    yield return new TestCaseData("public static void F(Span<byte> d) { d[1]++; }",
      "def f(d: bytearray) -> None:\n    \"\"\"d: a bytearray, a list or a view of one, which is written to.\"\"\"\n").SetName("Bytes_Stepped");
    yield return new TestCaseData("public static int F(ReadOnlySpan<int> d) => d[0];",
      "def f(d: list[int]) -> int:\n    \"\"\"d: a list or a view of one.\"\"\"\n").SetName("Numbers_Read");
    yield return new TestCaseData("public static void F(Span<int> d) { d[0] = 1; }",
      "def f(d: list[int]) -> None:\n    \"\"\"d: a list or a view of one, which is written to.\"\"\"\n").SetName("Numbers_Written");
    yield return new TestCaseData("public static void F(Span<byte> d, ReadOnlySpan<byte> e) { d[0] = e[0]; }",
      "def f(d: bytearray, e: bytes) -> None:\n    \"\"\"d: a bytearray, a list or a view of one, which is written to. e: bytes, a bytearray, a list or a view of one.\"\"\"\n").SetName("TwoParameters");
    yield return new TestCaseData("public static int F(ReadOnlySpan<byte> d) => G(d, 0); static int G(ReadOnlySpan<byte> e, int i) => i == 9 ? 0 : i > 3 ? e[i] : G(e, i + 1);",
      "def f(d: bytes) -> int:\n    \"\"\"d: bytes").SetName("HandedToAFunctionThatReads");
    yield return new TestCaseData("public static void F(Span<byte> d) { G(d, 3); } static void G(Span<byte> e, int i) { if (i > 0) { e[i] = 1; G(e, i - 1); } }",
      "def f(d: bytearray) -> None:\n    \"\"\"d: a bytearray").SetName("HandedToAFunctionThatWrites");
  }

  [TestCaseSource(nameof(Parameters))]
  public void ASpanOnlyIndexed_IsWhatTheCallerHas(string members, string expected)
    => Assert.That(Python(members), Does.Contain(expected).And.Not.Contain("_PlyView"));

  /// <summary>Uses that take a part of a span, or pass it on as a view.</summary>
  [TestCase("public static int F(ReadOnlySpan<byte> d) => d.Slice(1)[0];", TestName = "Sliced")]
  [TestCase("public static int F(ReadOnlySpan<byte> d) { d = d.Slice(1); return d[0]; }", TestName = "Reassigned")]
  [TestCase("public static int F(ReadOnlySpan<byte> d) => G(d); static int G(ReadOnlySpan<byte> e) { var s = 0; while (e.Length > 0) { s += e[0]; e = e.Slice(1); } return s; }", TestName = "HandedToAFunctionThatSlices")]
  [TestCase("public static int F(ReadOnlySpan<byte> d) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(d)[0];", TestName = "Reinterpreted")]
  public void ASpanTakenApart_IsAView(string members)
    => Assert.That(Python(members), Does.Contain("def f(d: _PlyView) -> int:").And.Contain("class _PlyView:"));

  /// <summary>A parameter of the same name in another function that needs a view does not make this one a view.</summary>
  [Test]
  public void EachFunctionDecidesForItself() {
    var text = Python("public static int F(ReadOnlySpan<byte> d) => d[0]; public static int G(ReadOnlySpan<byte> d) => d.Slice(1)[0];");
    Assert.That(text, Does.Contain("def f(d: bytes) -> int:").And.Contain("def g(d: _PlyView) -> int:"));
  }

  [Test]
  public void ALoopOverAWholeSpan_IsOverItsElements() {
    var text = Python("public static uint F(ReadOnlySpan<uint> d) { uint s = 0; foreach (var b in d) { if (b == 3) continue; s ^= b; } return s; }");
    Assert.That(text, Does.Contain("    for b in d:\n        if b == 3:\n            continue\n"));
  }

  /// <summary>Loops that read the counter besides, start later or read another span keep the index, which the range holds above zero.</summary>
  [TestCase("public static int F(ReadOnlySpan<byte> d) { var s = 0; for (var i = 0; i < d.Length; i++) { var b = d[i]; s += b * i; } return s; }", "for i in range(len(d)):", TestName = "CounterReadBesides")]
  [TestCase("public static int F(ReadOnlySpan<byte> d) { var s = 0; for (var i = 1; i < d.Length; i++) { var b = d[i]; s += b; } return s; }", "for i in range(1, len(d)):", TestName = "StartsLater")]
  [TestCase("public static int F(ReadOnlySpan<byte> d, ReadOnlySpan<byte> e) { var s = 0; for (var i = 0; i < d.Length; i++) { var b = e[i]; s += b; } return s; }", "for i in range(len(d)):", TestName = "ReadsAnotherSpan")]
  [TestCase("public static int F(ReadOnlySpan<byte> d) { var s = 0; for (var i = 0; i < d.Length; i++) s++; return s; }", "for i in range(len(d)):", TestName = "ReadsNoElement")]
  public void AnyOtherLoop_CountsItsIndex(string member, string loop)
    => Assert.That(Python(member), Does.Contain(loop).And.Not.Contain("_ply_index"));

  /// <summary>A span whose length changes in the loop is measured in every pass.</summary>
  [Test]
  public void ALoopThatShortensItsSpan_StaysAWhile()
    => Assert.That(Python("public static int F(ReadOnlySpan<byte> d) { var s = 0; for (var i = 0; i < d.Length; i++) { s += d[i]; d = d.Slice(1); } return s; }"), Does.Contain("while i < len(d):"));

  [Test]
  public void AnIndexThatMayBeNegative_KeepsItsTest()
    => Assert.That(Python("public static int F(ReadOnlySpan<byte> d, int i) => d[i];"), Does.Contain("return d[_ply_index(i)]"));

  [Test]
  public void WithoutReinterpretation_AViewHasNoFormats() {
    var text = Python("public static int F(ReadOnlySpan<byte> d) => d.Slice(1)[0];");
    Assert.That(text, Does.Not.Contain("self.code").And.Not.Contain("struct").And.Not.Contain("_ply_read_bytes").And.Not.Contain("self.size").And.Not.Contain("source.size"));
    Assert.That(text, Does.Not.Contain("__setitem__").And.Not.Contain("__iter__"), "nothing writes to the view or walks it");
    Assert.That(text, Does.Contain("        at = self._at(index)\n        return self.array[at]\n"));
  }

  [Test]
  public void AMemberTheModuleReaches_IsWritten() {
    Assert.That(Python("public static void F(Span<byte> d) { d.Slice(1)[0] = 1; }"), Does.Contain("        at = self._at(index)\n        self.array[at] = value\n").And.Not.Contain("__iter__"));
    Assert.That(Python("public static int F(ReadOnlySpan<byte> d) { var s = 0; foreach (var b in d.Slice(1)) s += b; return s; }"), Does.Contain("def __iter__(self)").And.Not.Contain("__setitem__"));
  }

  /// <summary>The endian accesses keep telling a view from a list, and need no formats for it.</summary>
  [Test]
  public void EndianAccesses_WithoutReinterpretation_ReadTheListOfTheView() {
    var text = Python("""
      public static uint R(ReadOnlySpan<byte> d) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d);
      public static void W(Span<byte> d, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(d, v);
      """);
    Assert.That(text, Does.Contain("    return bytes(buffer.array[buffer.start + offset:buffer.start + offset + size])\n").And.Not.Contain("_ply_read_bytes"));
    Assert.That(text, Does.Contain("    else:\n        buffer.array[buffer.start + offset:buffer.start + offset + len(data)] = data\n").And.Not.Contain("_ply_write_bytes"));
  }

  [Test]
  public void WithReinterpretation_AViewKeepsItsFormats() {
    var text = Python("public static int F(ReadOnlySpan<byte> d) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(d)[0];");
    Assert.That(text, Does.Contain("self.code = \"\"").And.Contain("def _ply_read_bytes(").And.Contain("* self.size"));
  }

}
