using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Support;

namespace Polypiler.Tests.Optimize.Cost;

/// <summary>
/// The cost harnesses of #2201 benchmark the helpers the backends emit (row 12 of the test design): every helper
/// of a harness is, text for text, the function the backend writes for the profile. A profile with a native form
/// of an operation emits its helper only when the native form is taken away, which the tests do by a capability
/// table without it. The C# harness also stays one source: C# 2 against ref-net2-0, and C# 14 with NATIVE.
/// </summary>
[TestFixture]
public sealed class CostHarnessTests {

  private const string CSharpHarness = "tests/benchmarks/cost/csharp/CostHarness.cs";

  private static readonly IrIntrinsicOp[] _bitOperations = [
    IrIntrinsicOp.RotateLeft, IrIntrinsicOp.RotateRight, IrIntrinsicOp.PopCount, IrIntrinsicOp.LeadingZeroCount, IrIntrinsicOp.TrailingZeroCount, IrIntrinsicOp.ByteSwap
  ];

  /// <summary>The operations the harnesses price, as C# the frontend imports.</summary>
  private static readonly IrModule _operations = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(
    "public static uint Rol(uint x, int n) => System.Numerics.BitOperations.RotateLeft(x, n); "
    + "public static uint Ror(uint x, int n) => System.Numerics.BitOperations.RotateRight(x, n); "
    + "public static int Pop(uint x) => System.Numerics.BitOperations.PopCount(x); "
    + "public static int Lzc(uint x) => System.Numerics.BitOperations.LeadingZeroCount(x); "
    + "public static int Tzc(uint x) => System.Numerics.BitOperations.TrailingZeroCount(x); "
    + "public static uint Bswap(uint x) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x); "
    // Named as the library's helpers are, so that these take their names with an underscore, as in the harness.
    + "public static ulong Add64(ulong a, ulong b) => a + b; public static ulong Sub(ulong a, ulong b) => a - b; "
    + "public static ulong And64(ulong a, ulong b) => a & b; public static ulong Or64(ulong a, ulong b) => a | b; "
    + "public static ulong Xor64(ulong a, ulong b) => a ^ b; public static ulong Shl(ulong a, int b) => a << b; "
    + "public static ulong Shr(ulong a, int b) => a >> b; public static ulong Mul(ulong a, ulong b) => a * b; "
    + "public static uint Mul32(uint a, uint b) => a * b;"));

  private static readonly string[] _bitHelpers = ["RotateLeft32", "RotateRight32", "PopCount32", "LeadingZeroCount32", "TrailingZeroCount32", "ByteSwap32"];

  /// <summary>The C# table of a profile with the bit operations as helpers only, as a profile without them has.</summary>
  private static CSharpCapabilities HelpersOnly() => new(CSharpCapabilities.Default.Rows.Select(row =>
    row.Operation is { } operation && _bitOperations.Contains(operation) && row.Operands.SequenceEqual([IrTypeKind.U32])
      ? CSharpCapability.OfOperation(row.Name, null, operation, row.Operands, null).WithLibrary(IntegerLibrary.Call)
      : row));

  /// <summary>The lines of a source as the C# preprocessor leaves them with or without NATIVE.</summary>
  private static string Preprocessed(string text, bool native) {
    var kept = new List<string>();
    bool? branch = null;
    foreach (var line in text.Split('\n')) {
      switch (line) {
        case "#if NATIVE": branch = native; continue;
        case "#else": branch = !branch; continue;
        case "#endif": branch = null; continue;
      }
      if (branch != false)
        kept.Add(line);
    }
    return string.Join('\n', kept);
  }

  /// <summary>A private static method of C# text: its line alone when it is an expression body, else through its closing brace.</summary>
  private static string CSharpMethod(string text, string name) {
    var lines = text.Split('\n');
    var start = Array.FindIndex(lines, line => Regex.IsMatch(line, $@"^  private static \w+ {Regex.Escape(name)}\("));
    Assert.That(start, Is.Not.Negative, $"no method {name}");
    if (lines[start].EndsWith(';'))
      return lines[start];
    var end = Array.FindIndex(lines, start, line => line == "  }");
    return string.Join('\n', lines[start..(end + 1)]);
  }

  /// <summary>A top-level function of JavaScript text, through its closing brace.</summary>
  private static string JavaScriptFunction(string text, string name) {
    var lines = text.Split('\n');
    var start = Array.FindIndex(lines, line => line.StartsWith($"function {name}(", StringComparison.Ordinal));
    Assert.That(start, Is.Not.Negative, $"no function {name}");
    var end = Array.FindIndex(lines, start, line => line == "}");
    return string.Join('\n', lines[start..(end + 1)]);
  }

  [TestCase("net2.0", false)]
  [TestCase("net10.0", true)]
  public void CSharpHelpers_AreTheEmittedHelpers(string profile, bool native) {
    var emitted = LegalizedCSharp.Emit(_operations, CSharpProfile.Parse(profile), null, native ? HelpersOnly() : null).Single().Content;
    var harness = Preprocessed(DocumentationChecks.ReadLf(CSharpHarness), native);
    foreach (var helper in _bitHelpers)
      Assert.That(CSharpMethod(harness, helper), Is.EqualTo(CSharpMethod(emitted, helper)), helper);
  }

  [TestCase("es5", new[] { "$imul", "Add64_", "Subtract64", "And64_", "Or64_", "Xor64_", "ShiftLeft64", "ShiftRightLogical64", "Multiply64", "MulHighUnsigned32" })]
  [TestCase("es2022", new string[0])]
  public void JavaScriptHelpers_AreTheEmittedHelpers(string profile, string[] wide) {
    // Without Math.clz32 the leading zero count is a helper in every level, as it is in es5.
    var capabilities = new JavaScriptCapabilities(JavaScriptCapabilities.Standard.Entries.Select(entry => entry.Name == "Math.clz32" ? entry with { Since = int.MaxValue } : entry));
    var emitted = LegalizedJavaScript.Emit(_operations, JavaScriptProfile.Parse(profile), capabilities).Single().Content;
    var harness = DocumentationChecks.ReadLf($"tests/benchmarks/cost/javascript/cost-{profile}.js");
    foreach (var helper in _bitHelpers.Concat(wide))
      Assert.That(JavaScriptFunction(harness, helper), Is.EqualTo(JavaScriptFunction(emitted, helper)), helper);
  }

  [Test]
  public void JavaScriptHarnesses_HaveNoHelperTheBackendDoesNotEmit() {
    foreach (var profile in new[] { "es5", "es2022" }) {
      var harness = DocumentationChecks.ReadLf($"tests/benchmarks/cost/javascript/cost-{profile}.js");
      var declared = Regex.Matches(harness, @"^function (\$?\w+)\(", RegexOptions.Multiline).Select(match => match.Groups[1].Value).TakeWhile(name => name != "u32" && name != "operands");
      Assert.That(declared, Is.SubsetOf(_bitHelpers.Concat(["$imul", "Add64_", "Subtract64", "And64_", "Or64_", "Xor64_", "ShiftLeft64", "ShiftRightLogical64", "Multiply64", "MulHighUnsigned32"])), profile);
    }
  }

  [Test]
  public void CSharpHarness_IsCSharp2AgainstRefNet20() {
    var text = DocumentationChecks.ReadLf(CSharpHarness);
    Assert.That(GeneratedCSharp.ComplaintsFor(text, "net2.0", CSharpProfile.Parse("net2.0").LanguageVersionName), Is.Empty);
  }

  [Test]
  public void CSharpHarness_WithNative_IsCSharp14OfNet10() {
    var text = "#define NATIVE\n" + DocumentationChecks.ReadLf(CSharpHarness);
    Assert.That(GeneratedCSharp.ComplaintsFor(text, "net10.0", CSharpProfile.Parse("net10.0").LanguageVersionName), Is.Empty);
  }

}
