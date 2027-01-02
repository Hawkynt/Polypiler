using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// O0624 (#4624): sums that are reduced by a constant in every pass of a loop are reduced once in a block of passes, as
/// many as the word holds the sums of; any other loop stays, with the first check that refused it in the report.
/// </summary>
[TestFixture]
public sealed class DelayedModularReductionTests {

  private static readonly RuleTarget _delayed = RuleTarget.Neutral with { DelayedReductions = true };

  private static IrModule Import(string members) => PrototypeFixture.Import("F.cs", "using System; " + PrototypeFixture.Wrap(members));

  private static OptimizationResult Only(IrModule module, params string[] disabled) => Optimizer.Run(module, new OptimizerOptions {
    Target = _delayed, Verify = true, Disabled = RuleTable.Default.Ids.Concat(disabled).ToHashSet()
  });

  private const string Adler = "public static uint F(byte[] data) { uint a = 1, b = 0; for (var i = 0; i < data.Length; i++) { a = (a + data[i]) % 65521; b = (b + a) % 65521; } return b << 16 | a; }";

  private static OptimizationResult Delayed(string members, string detail) {
    var result = Only(Import(members));
    Assert.That(result.Remarks.OfType<AppliedRemark>().Select(remark => remark.Detail), Is.EqualTo(new[] { detail }), string.Join("\n", result.Remarks));
    return result;
  }

  private static RefusedRemark Refused(string members) {
    var module = Import(members);
    var result = Only(module);
    Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(module)));
    Assert.That(result.Applications, Is.Empty);
    return result.Remarks.OfType<RefusedRemark>().Single();
  }

  /// <summary>Adler-32 as RFC 1950 defines it, in 64 bits that nothing overflows.</summary>
  private static uint AdlerOf(byte[] data) {
    ulong a = 1, b = 0;
    foreach (var value in data)
      (a, b) = ((a + value) % 65521, (b + (a + value) % 65521) % 65521);

    return (uint)(b << 16 | a);
  }

  [Test]
  public void Adler32_ReducesEvery5552Bytes() {
    var after = Delayed(Adler, "reduced once in 5552 passes").Module;
    Assert.That(IrInterpreter.Call(after, "F", ["Wikipedia"u8.ToArray()]), Is.EqualTo(0x11E60398u));
    Assert.That(IrInterpreter.Call(after, "F", [Array.Empty<byte>()]), Is.EqualTo(1u));
  }

  /// <summary>Lengths around the limit of a block, of the greatest byte: one pass more in a block would wrap the second sum around.</summary>
  [TestCase(5551)]
  [TestCase(5552)]
  [TestCase(5553)]
  [TestCase(11104)]
  [TestCase(11105)]
  public void TheGreatestBytes_GiveTheChecksum(int length) {
    var data = Enumerable.Repeat((byte)255, length).ToArray();
    Assert.That(IrInterpreter.Call(Only(Import(Adler)).Module, "F", [data]), Is.EqualTo(AdlerOf(data)));
  }

  /// <summary>The values zlib.adler32 of CPython gives, for lengths around a block.</summary>
  [TestCase(5551, 1443076749u)]
  [TestCase(5552, 4052720524u)]
  [TestCase(5553, 2385091723u)]
  [TestCase(11104, 4285478694u)]
  public void ZlibAgrees(int length, uint checksum) => Assert.That(AdlerOf([.. Enumerable.Repeat((byte)255, length)]), Is.EqualTo(checksum));

  /// <summary>Other sums of words of other widths, and the passes their blocks may have.</summary>
  [TestCase("public static int F(byte[] d) { int a = 1, b = 0; for (var i = 0; i < d.Length; i++) { a = (a + d[i]) % 65521; b = (b + a) % 65521; } return b ^ a; }", "reduced once in 3854 passes", TestName = "AWordWithASign")]
  [TestCase("public static ulong F(byte[] d) { ulong a = 1, b = 0; for (var i = 0; i < d.Length; i++) { a = (a + d[i]) % 65521; b = (b + a) % 65521; } return b ^ a; }", "reduced once in 65536 passes", TestName = "SumsOf64Bits")]
  [TestCase("public static uint F(byte[] d) { uint a = 0; for (var i = 0; i < d.Length; i++) a = (a + d[i] * 3u) % 97; return a; }", "reduced once in 65536 passes", TestName = "AProductWithAConstant")]
  [TestCase("public static uint F(byte[] d) { uint a = 0, b = 7; for (var i = 0; i < d.Length; i++) { var x = d[i] & 15u; a = (x + a) % 255; b = (b + 2 * a + x) % 255; } return a + b * 256; }", "reduced once in 16903 passes", TestName = "AVariableOfThePass")]
  [TestCase("public static uint F(byte[] d) { uint a = 0; for (var i = 0; i < 9; i++) a = (a + d[i]) % 97; return a; }", "reduced once behind 9 passes", TestName = "FewPasses_AreOneBlock")]
  [TestCase("public static uint F(byte[] d) { uint a = 0; for (var k = 0; k < 2; k++) for (var i = 0; i < d.Length; i++) a = (a + d[i]) % 97; return a; }", "reduced once in 65536 passes", TestName = "ALoopInALoop")]
  [TestCase("public static uint F(byte[] d) { uint a = 0; for (var i = 2; i < d.Length; i++) a = (a + d[i]) % 97; return a; }", "reduced once in 65536 passes", TestName = "AStartBehindZero")]
  public void Sums_AreReducedOnceInABlock(string members, string detail) {
    var before = Import(members);
    var after = Delayed(members, detail).Module;
    var random = new Random(4624);
    foreach (var length in new[] { 0, 1, 2, 3, 8, 9, 10, 100, 4000, 8000 })
      foreach (var greatest in new[] { true, false }) {
        var data = Enumerable.Range(0, length).Select(_ => greatest ? (byte)255 : (byte)random.Next(256)).ToArray();
        Assert.That(Outcome(after, data), Is.EqualTo(Outcome(before, data)), $"{length} bytes");
      }
  }

  private static object? Outcome(IrModule module, params object[] arguments) {
    try {
      return IrInterpreter.Call(module, "F", arguments);
    } catch (Exception exception) {
      return exception.GetType().Name + exception.Message;
    }
  }

  /// <summary>A start above the modulus counts for the block: what a checksum is continued from may be any number of 16 bits.</summary>
  [TestCase("65535", "reduced once in 5552 passes")]
  [TestCase("1048575", "reduced once in 3000 passes")]
  public void TheStart_Counts(string mask, string detail) {
    var members = $"public static uint F(byte[] d, uint s) {{ uint a = s & {mask}, b = s & {mask}; for (var i = 0; i < d.Length; i++) {{ a = (a + d[i]) % 65521; b = (b + a) % 65521; }} return b << 16 | a; }}";
    var after = Delayed(members, detail).Module;
    var data = Enumerable.Repeat((byte)255, 5600).ToArray();
    foreach (var start in new[] { 0u, 65520u, 65521u, uint.MaxValue })
      foreach (var length in new[] { 0, 1, 5600 })
        Assert.That(IrInterpreter.Call(after, "F", [data[..length], start]), Is.EqualTo(IrInterpreter.Call(Import(members), "F", [data[..length], start])));
  }

  /// <summary>Each precondition with a loop that fails it, and the reason the report gives.</summary>
  [TestCase("for (var i = 0; i < d.Length; i++) { s = (s + d[i]) % 65521; o[i] = (int)s; }", "used in the loop", TestName = "EveryReducedValueIsStored")]
  [TestCase("for (var i = 0; i < d.Length; i++) { s = (s + d[i]) % 65521; if (s == 7) n++; }", "used in the loop", TestName = "AReducedValueIsCompared")]
  [TestCase("for (var i = 0; i < d.Length; i++) { uint p = 1; p = (p + d[i]) % 65521; }", "used in the loop", TestName = "AVariableOfOnePass")]
  [TestCase("for (var i = 0; i < d.Length; i++) s = (s + (s = d[i])) % 65521;", "used in the loop", TestName = "ASumThatWritesTheVariable")]
  [TestCase("for (var i = 0; i < d.Length; i++) { s = (s + d[i]) % 65521; if (d[i] == 7) break; }", "be left with a sum", TestName = "ABreak")]
  [TestCase("for (var i = 0; i < d.Length; i++) { if (d[i] == 7) continue; s = (s + d[i]) % 65521; }", "be left with a sum", TestName = "AContinue")]
  [TestCase("for (var i = 0; i < d.Length; i++) { s = (s + d[i]) % 65521; if (d[i] == 7) return s; }", "be left with a sum", TestName = "AReturn")]
  [TestCase("try { for (var i = 0; i < n; i++) s = (s + d[i]) % 65521; } catch (IndexOutOfRangeException) { }", "be left with a sum", TestName = "AnExceptionTheFunctionCatches")]
  [TestCase("for (var i = 0; i < n; i++) t = (t + o[i]) % 65521;", "may be below zero", TestName = "ADividendBelowZero")]
  [TestCase("t = n; for (var i = 0; i < d.Length; i++) t = (t + d[i]) % 65521;", "may be below zero", TestName = "AStartBelowZero")]
  [TestCase("for (var i = 0; i < d.Length; i++) s = (s * s + d[i]) % 65521;", "no sum or product with a constant", TestName = "AProductOfTwoVariables")]
  [TestCase("for (var i = 0; i < d.Length; i++) s = (s * 31 + d[i]) % 65521;", "fit for 3 passes", TestName = "AProductThatGrows")]
  [TestCase("s = (uint)n; for (var i = 0; i < d.Length; i++) s = (s + d[i]) % 65521;", "fit for 0 passes", TestName = "AStartThatFillsTheWord")]
  [TestCase("for (var i = 0; i < d.Length; i++) { s = (s + d[i]) % 65521; r = (r + s) % 65519; }", "different constants", TestName = "TwoConstants")]
  [TestCase("for (var i = 0; i < n; i++) { s = (s + d[i]) % 65521; n--; }", "an end that stays", TestName = "AnEndTheLoopWrites")]
  [TestCase("for (var i = 0; i < d.Length; i += 2) s = (s + d[i]) % 65521;", "count by one", TestName = "AStepOfTwo")]
  [TestCase("for (var i = n; i < d.Length; i++) s = (s + d[i]) % 65521;", "start below zero", TestName = "ACounterBelowZero")]
  public void AnyOtherLoop_Stays(string loop, string reason) {
    var refused = Refused($"public static uint F(byte[] d, int[] o, int n) {{ uint s = 0, r = 0; int t = 0; {loop} return s + r + (uint)t + (uint)n; }}");
    Assert.That(refused.Rule, Is.EqualTo("O0624"));
    Assert.That(refused.Detail, Does.Contain(reason));
  }

  [Test]
  public void TheReport_NamesThePasses() {
    var result = Only(Import(Adler));
    Assert.That(result.Applications.Single().ToString(), Does.StartWith("O0624 delayed modular reduction: 'F' statement "));
    Assert.That(result.Remarks.Single().ToString(), Does.StartWith("O0624 applied: 'F' statement ").And.EndWith(": reduced once in 5552 passes"));
  }

  /// <summary>A second run finds no remainder in a pass.</summary>
  [Test]
  public void ASecondRun_ChangesNothing() {
    var once = Only(Import(Adler)).Module;
    Assert.That(IrText.Of(Only(once).Module), Is.EqualTo(IrText.Of(once)));
  }

  /// <summary>Switched off, at the level <c>none</c> and for a target that says nothing: the module as it was and no entry.</summary>
  [Test]
  public void SwitchedOff_NothingHappens() {
    var module = Import(Adler);
    foreach (var options in new[] {
      new OptimizerOptions { Target = _delayed, Disabled = new HashSet<string> { "O0624" } },
      new OptimizerOptions { Target = _delayed, Level = OptimizationLevel.None },
      new OptimizerOptions()
    }) {
      var result = Optimizer.Run(module, options);
      Assert.That(result.Module.Functions.Sum(function => IrBodies.Statements(function.Body).Count(statement => statement is IrFor or IrWhile)), Is.EqualTo(1));
      Assert.That(result.Remarks.Where(remark => remark.Rule == "O0624"), Is.Empty);
    }
  }

  /// <summary>The pass through its interface, for the functions of a scope only.</summary>
  [Test]
  public void TheScope_LimitsThePass() {
    var module = Import(Adler + " " + Adler.Replace("F(", "G(", StringComparison.Ordinal));
    var applied = new List<string>();
    var result = new DelayedModularReduction().Run(module, function => function.Name == "G", (function, _) => applied.Add(function));
    Assert.That(applied, Is.EqualTo(new[] { "G" }));
    Assert.That(IrInterpreter.Call(result, "G", ["Wikipedia"u8.ToArray()]), Is.EqualTo(0x11E60398u));
    Assert.That(new DelayedModularReduction().Run(module, _ => false, (_, _) => { }), Is.SameAs(module));
  }

  [Test]
  public void RandomSums_GiveTheSame() => AssertSame(200);

  [Test, Category("Slow")]
  public void FiveThousandRandomSums_GiveTheSame() => AssertSame(5000);

  /// <summary>Random sums of 32 and 64 bits, 32 inputs each: moduli up to the edge of the word, so that blocks are short, and inputs of the greatest values.</summary>
  private static void AssertSame(int functions) {
    var random = new Random(624);
    var delayed = 0;
    foreach (var batch in Enumerable.Range(0, functions).Select(_ => RandomFunction(random)).Chunk(50)) {
      var before = Import(string.Concat(batch.Select((body, number) => $"public static ulong F{number}(byte[] d, uint[] o, int n) {{ {body} }} ")));
      var result = Only(before);
      delayed += result.Applications.Count;
      for (var number = 0; number < batch.Length; ++number)
        for (var input = 0; input < 32; ++input) {
          var (length, kind) = (random.Next(60), random.Next(3));
          var data = Enumerable.Range(0, length).Select(_ => kind == 0 ? (byte)255 : (byte)random.Next(256)).ToArray();
          var words = Enumerable.Range(0, length).Select(_ => kind == 0 ? uint.MaxValue : (uint)random.NextInt64(1L << 32)).ToArray();
          var n = random.Next(6) switch { 0 => -1, 1 => length + 1, 2 => int.MinValue, _ => random.Next(length + 1) };
          Assert.That(Result(result.Module, number, data, words, n), Is.EqualTo(Result(before, number, data, words, n)), $"{length} elements, n = {n}: {batch[number]}");
        }
    }

    Assert.That(delayed, Is.GreaterThan(functions / 6), "the generator makes sums the pass takes");
  }

  private static string Result(IrModule module, int number, byte[] data, uint[] words, int n) {
    try {
      return $"{IrInterpreter.Call(module, $"F{number}", [data.ToArray(), words.ToArray(), n])}";
    } catch (Exception exception) {
      return exception.GetType().Name;
    }
  }

  private static string RandomFunction(Random random) {
    string Pick(params string[] choices) => choices[random.Next(choices.Length)];
    var (type, suffix) = random.Next(4) switch { 0 => ("int", ""), 1 => ("ulong", "ul"), _ => ("uint", "u") };
    // Moduli near the edge of the word leave room for a few passes only.
    var modulus = type switch {
      "int" => Pick("97", "65521", "100000007", "268435399", "2147483647"),
      "ulong" => Pick("65521", "4294967291", "1152921504606846975", "2305843009213693951"),
      _ => Pick("97", "65521", "268435399", "477218588", "4294967291")
    } + suffix;
    var term = type == "ulong" ? Pick("d[i]", "o[i]", "(ulong)o[i] * 3ul") : type == "uint" ? Pick("d[i]", "o[i]", "d[i] * 5u", "o[i] % 1000u") : Pick("d[i]", "(int)o[i]", "(d[i] & 15)");
    var second = Pick("", "", $"b = (b + a) % {modulus};", $"b = (2{suffix} * a + b + {term}) % {modulus};", $"b = (b * 3{suffix} + a) % {modulus};", $"b = (b + a) % {modulus}; b = (b + 1{suffix}) % {modulus};", "if (a == 5) n++;");
    return $"{type} a = {Pick("0", "1", "96")}, b = 0; for (var i = {Pick("0", "0", "1")}; i < {Pick("d.Length", "n", "20")}; i++) {{ a = (a + {term}) % {modulus}; {second} }} return (ulong)a * 1000003ul + (ulong)b;";
  }

}
