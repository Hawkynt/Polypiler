using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Frontends.Arm32.Decoding;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Arm32;

/// <summary>Checks the A32 decoder against a fresh pinned LLVM recording of the fixture words and against llvm-mc on fuzzed words (#920).</summary>
[TestFixture, Layer("native"), Category("Acceptance"), Category("EndToEnd")]
[RequiresToolchain("llvm"), RequiresToolchain("clang"), RequiresToolchain("lld")]
public sealed class A32DecoderDifferentialTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private static readonly string _fixtures = Path.Combine(_root, "tests", "fixtures", "native", "arm32", "decode");
  private static readonly string _tools = Path.Combine(_root, "tooling", "machine");

  [Test]
  public void EveryRecordedWordMatchesAnIndependentBuild() {
    var scratch = Directory.CreateTempSubdirectory("polypiler-a32-").FullName;
    try {
      var fresh = Path.Combine(scratch, "a32.expected.json");
      Run(Python, Path.Combine(_tools, "arm-expected.py"), Path.Combine(_fixtures, "a32.hex.txt"), "--output", fresh);
      using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, "a32.expected.json")));
      using var oracle = JsonDocument.Parse(File.ReadAllText(fresh));
      Assert.That(JsonElement.DeepEquals(oracle.RootElement, recorded.RootElement), Is.True, "pinned LLVM observations");
      Assert.That(oracle.RootElement.GetArrayLength(), Is.EqualTo(1000));
      var decoder = new ArmDecoder();
      foreach (var row in oracle.RootElement.EnumerateArray()) {
        var word = row.GetProperty("word").GetString()!;
        var result = decoder.Decode(uint.Parse(word, NumberStyles.HexNumber, CultureInfo.InvariantCulture), row.GetProperty("address").GetUInt64(), ArmFeatures.Idiv);
        var instruction = result.Instruction;
        Assert.That(instruction, Is.Not.Null, word);
        if (ArmGroups.IsOpaque(instruction!.Group)) {
          Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("PLY3802"), word);
          continue;
        }
        var target = row.GetProperty("target");
        Assert.That((instruction.Text, instruction.Flow, instruction.Target), Is.EqualTo((
          row.GetProperty("text").GetString(),
          Enum.Parse<FlowKind>(row.GetProperty("flow").GetString()!),
          target.ValueKind == JsonValueKind.Null ? null : (ulong?)target.GetUInt64())), word);
      }
    } finally {
      Directory.Delete(scratch, recursive: true);
    }
  }

  [Test]
  public void EveryRefusedWordIsRefusedByLlvmToo() {
    var rows = File.ReadAllLines(Path.Combine(_fixtures, "a32-invalid.hex.txt"))
      .Where(line => !line.StartsWith('#'))
      .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
      .ToArray();
    Assert.That(rows, Has.Length.EqualTo(16));
    var decoder = new ArmDecoder();
    foreach (var (word, features, code) in rows.Select(row => (uint.Parse(row[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture), row[1], row[2]))) {
      var result = decoder.Decode(word, 0x8000, features == "idiv" ? ArmFeatures.Idiv : ArmFeatures.None);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }), $"{word:X8}");
      var verdicts = Llvm([word], features == "idiv" ? "+hwdiv-arm" : "-hwdiv-arm");
      Assert.That(verdicts[0].Refused, Is.True, $"{word:X8}");
    }
  }

  /// <summary>
  /// Test-design row 14: 200 000 random words (seed 9). Where the decoder lifts a word llvm-mc decodes it to the same
  /// text without a warning; where the decoder calls it UNDEFINED llvm-mc refuses it. The decoder is stricter than
  /// llvm-mc where the manual says UNPREDICTABLE and llvm-mc does not check; the words of the opaque groups are not
  /// compared. llvm-mc flags STRD (immediate) whenever imm4L is 15, as if it were a register offset of the PC; the
  /// manual has no such rule, so those words are not disagreements.
  /// </summary>
  [Test]
  public void FuzzedWordsAgreeWithLlvm() {
    var random = new Random(9);
    var buffer = new byte[4];
    var words = new uint[200_000];
    for (var index = 0; index < words.Length; index++) {
      random.NextBytes(buffer);
      words[index] = BitConverter.ToUInt32(buffer);
    }
    var verdicts = Llvm(words, "+hwdiv-arm");
    var decoder = new ArmDecoder();
    var disagreements = new List<string>();
    var lifted = 0;
    for (var index = 0; index < words.Length; index++) {
      var word = words[index];
      var result = decoder.Decode(word, 0x8000, ArmFeatures.Idiv);
      var (refused, text) = verdicts[index];
      if (result.Instruction is { Mnemonic: not ArmMnemonic.Opaque } instruction) {
        lifted++;
        var strdQuirk = instruction.Mnemonic == ArmMnemonic.Strd && (word & 0x0040000F) == 0x0040000F;
        if ((refused || text != instruction.Text) && !strdQuirk)
          disagreements.Add($"{word:X8}: '{instruction.Text}', llvm-mc '{text ?? "refused"}'");
      } else if (result.Diagnostics.Single().Code == "PLY3800" && !refused)
        disagreements.Add($"{word:X8}: undefined, llvm-mc '{text}'");
    }
    Assert.That(disagreements.Take(20), Is.Empty, $"{disagreements.Count} disagreements");
    Assert.That(lifted, Is.GreaterThan(50_000));
  }

  /// <summary>llvm-mc's verdict on each word: refused (an invalid or potentially undefined encoding) and the text it prints.</summary>
  private static (bool Refused, string? Text)[] Llvm(IReadOnlyList<uint> words, string attributes) {
    var scratch = Path.GetTempFileName();
    try {
      var input = new StringBuilder();
      foreach (var word in words)
        input.Append(CultureInfo.InvariantCulture, $"0x{word & 0xFF:x2} 0x{(word >> 8) & 0xFF:x2} 0x{(word >> 16) & 0xFF:x2} 0x{word >> 24:x2}\n");
      File.WriteAllText(scratch, input.ToString());
      var process = new ProcessRunner().Run(["llvm-mc", "--disassemble", "-triple=armv7a", $"--mattr={attributes}", "--show-encoding", scratch], TimeSpan.FromSeconds(300));
      Assert.That(process.TimedOut, Is.False, "llvm-mc");
      var refused = new HashSet<int>();
      var invalid = new HashSet<int>();
      foreach (Match match in Regex.Matches(process.StandardError, @":(\d+):1: warning: (invalid|potentially undefined) instruction encoding")) {
        var line = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
        refused.Add(line);
        if (match.Groups[2].Value == "invalid")
          invalid.Add(line);
      }
      using var texts = process.StandardOutput.Split('\n')
        .Select(line => Regex.Match(line, @"^\s*(.*?)\s*@ encoding: \["))
        .Where(match => match.Success)
        .Select(match => Regex.Replace(match.Groups[1].Value, @"\s+", " "))
        .GetEnumerator();
      var result = new (bool, string?)[words.Count];
      // A potentially undefined encoding is still printed; an invalid one is not.
      for (var index = 0; index < words.Count; index++)
        result[index] = (refused.Contains(index), !invalid.Contains(index) && texts.MoveNext() ? texts.Current : null);
      return result;
    } finally {
      File.Delete(scratch);
    }
  }

  private static string Python => OperatingSystem.IsWindows() ? "python" : "python3";

  private static void Run(string tool, params string[] args) {
    var process = new ProcessRunner().Run([tool, .. args], TimeSpan.FromSeconds(60));
    Assert.That(process.TimedOut, Is.False, tool);
    Assert.That(process.ExitCode, Is.Zero, process.StandardError);
  }

}
