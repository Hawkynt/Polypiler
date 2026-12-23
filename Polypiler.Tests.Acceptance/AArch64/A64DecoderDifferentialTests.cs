using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.Frontends.AArch64.Decoding;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.AArch64;

/// <summary>Checks every fixture word against a fresh pinned LLVM recording: alias text, address, flow and branch target.</summary>
[TestFixture, Layer("native"), Category("Acceptance"), Category("EndToEnd")]
[RequiresToolchain("llvm"), RequiresToolchain("clang"), RequiresToolchain("lld")]
public sealed class A64DecoderDifferentialTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private static readonly string _fixtures = Path.Combine(_root, "tests", "fixtures", "native", "aarch64", "decode");
  private static readonly string _tools = Path.Combine(_root, "tooling", "machine");

  [Test]
  public void EveryRecordedWordMatchesAnIndependentBuild() {
    var scratch = Directory.CreateTempSubdirectory("polypiler-a64-").FullName;
    try {
      var fresh = Path.Combine(scratch, "a64.expected.json");
      Run(Python, Path.Combine(_tools, "a64-expected.py"), Path.Combine(_fixtures, "a64.hex.txt"), "--output", fresh);
      using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, "a64.expected.json")));
      using var oracle = JsonDocument.Parse(File.ReadAllText(fresh));
      Assert.That(JsonElement.DeepEquals(oracle.RootElement, recorded.RootElement), Is.True, "pinned LLVM observations");
      Assert.That(oracle.RootElement.GetArrayLength(), Is.EqualTo(551));
      var decoder = new A64Decoder();
      foreach (var row in oracle.RootElement.EnumerateArray()) {
        var word = row.GetProperty("word").GetString()!;
        var result = decoder.Decode(uint.Parse(word, NumberStyles.HexNumber, CultureInfo.InvariantCulture), row.GetProperty("address").GetUInt64(), A64Features.Crc);
        var instruction = result.Instruction;
        Assert.That(instruction, Is.Not.Null, word);
        var target = row.GetProperty("target");
        Assert.That((instruction!.Alias, instruction.Flow, instruction.Target), Is.EqualTo((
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
    var rows = File.ReadAllLines(Path.Combine(_fixtures, "a64-invalid.hex.txt"))
      .Where(line => !line.StartsWith('#'))
      .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
      .ToArray();
    Assert.That(rows, Has.Length.EqualTo(7));
    var decoder = new A64Decoder();
    foreach (var (word, features, code) in rows.Select(row => (uint.Parse(row[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture), row[1], row[2]))) {
      var result = decoder.Decode(word, 0x400000, features == "crc" ? A64Features.Crc : A64Features.None);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }), $"{word:X8}");
      var text = string.Join(' ', Enumerable.Range(0, 4).Select(index => $"0x{(word >> (8 * index)) & 0xFF:x2}"));
      var scratch = Path.GetTempFileName();
      try {
        File.WriteAllText(scratch, text + "\n");
        var process = new ProcessRunner().Run(["llvm-mc", "--disassemble", "--triple=aarch64-unknown-linux-gnu", features == "crc" ? "--mattr=+crc" : "--mattr=-crc", scratch],
          TimeSpan.FromSeconds(45));
        var refused = process.StandardError.Contains("invalid instruction encoding", StringComparison.Ordinal);
        Assert.That(refused, Is.EqualTo(code != "PLY3852"), $"{word:X8}");
      } finally {
        File.Delete(scratch);
      }
    }
  }

  private static string Python => OperatingSystem.IsWindows() ? "python" : "python3";

  private static void Run(string tool, params string[] args) {
    var process = new ProcessRunner().Run([tool, .. args], TimeSpan.FromSeconds(60));
    Assert.That(process.TimedOut, Is.False, tool);
    Assert.That(process.ExitCode, Is.Zero, process.StandardError);
  }

}
