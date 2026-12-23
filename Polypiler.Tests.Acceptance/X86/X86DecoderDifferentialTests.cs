using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.BinaryFormats.Discovery;
using Polypiler.Core.Frontends.X86;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.X86;

/// <summary>Checks protected32 forms against a fresh pinned LLVM recording and follows a real i386 call.</summary>
[TestFixture, Layer("native"), Category("Acceptance"), Category("EndToEnd")]
[RequiresToolchain("llvm"), RequiresToolchain("clang"), RequiresToolchain("lld")]
public sealed partial class X86DecoderDifferentialTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private static readonly string _fixtures = Path.Combine(_root, "tests", "fixtures", "native", "x86", "decode");
  private static readonly string _tools = Path.Combine(_root, "tooling", "machine");

  [Test]
  public void EveryRecordedFormMatchesAnIndependentBuild() {
    using var scratch = new ScratchDirectory();
    var fresh = Path.Combine(scratch.Path, "core.expected.json");
    var image = Path.Combine(scratch.Path, "core.elf");
    Run(Python, Path.Combine(_tools, "x86-expected.py"), Path.Combine(_fixtures, "core.hex.txt"), "--output", fresh, "--image", image);
    using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, "core.expected.json")));
    using var oracle = JsonDocument.Parse(File.ReadAllText(fresh));
    Assert.That(JsonElement.DeepEquals(oracle.RootElement, recorded.RootElement), Is.True, "pinned LLVM observations");
    Assert.That(oracle.RootElement.GetArrayLength(), Is.EqualTo(203));
    var x86 = new X86Decoder();
    foreach (var row in oracle.RootElement.EnumerateArray()) {
      var bytes = row.GetProperty("bytes").GetString()!;
      var address = row.GetProperty("address").GetUInt64();
      var llvm = row.GetProperty("text").GetString()!;
      var result = x86.Decode(ParseBytes(bytes), address, X86Mode.Protected32);
      var instruction = result.Instruction;
      Assert.That(instruction, Is.Not.Null, bytes);
      var targetValue = row.GetProperty("target");
      var target = targetValue.ValueKind == JsonValueKind.Null ? null : (ulong?)targetValue.GetUInt64();
      var flow = Enum.Parse<FlowKind>(row.GetProperty("flow").GetString()!);
      Assert.That((instruction!.Length, instruction.Flow, instruction.Target),
        Is.EqualTo((row.GetProperty("length").GetInt32(), flow, target)), bytes);
      Assert.That(Normalize(instruction.ToString(), instruction), Is.EqualTo(Normalize(llvm, instruction)), bytes);
    }
  }

  /// <summary>The string, bit and BMI forms of #933 under every feature, against llvm-objdump with the same features.</summary>
  [Test]
  public void EveryExtensionFormMatchesAnIndependentBuildUnderItsFeatures() {
    using var scratch = new ScratchDirectory();
    var fresh = Path.Combine(scratch.Path, "ext.expected.json");
    Run(Python, Path.Combine(_tools, "x86-expected.py"), Path.Combine(_fixtures, "ext.hex.txt"), "--output", fresh,
      "--mattr=+popcnt,+lzcnt,+bmi,+bmi2,+movbe");
    using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, "ext.expected.json")));
    using var oracle = JsonDocument.Parse(File.ReadAllText(fresh));
    Assert.That(JsonElement.DeepEquals(oracle.RootElement, recorded.RootElement), Is.True, "pinned LLVM observations");
    Assert.That(oracle.RootElement.GetArrayLength(), Is.EqualTo(62));
    var all = X86Features.Popcnt | X86Features.Lzcnt | X86Features.Bmi1 | X86Features.Bmi2 | X86Features.Movbe;
    foreach (var row in oracle.RootElement.EnumerateArray()) {
      var bytes = row.GetProperty("bytes").GetString()!;
      var result = new X86Decoder().Decode(ParseBytes(bytes), row.GetProperty("address").GetUInt64(), X86Mode.Protected32, all);
      Assert.That(result.Diagnostics, Is.Empty, bytes);
      var instruction = result.Instruction!;
      Assert.That(instruction.Length, Is.EqualTo(row.GetProperty("length").GetInt32()), bytes);
      Assert.That(Normalize(instruction.ToString(), instruction), Is.EqualTo(Normalize(row.GetProperty("text").GetString()!, instruction)), bytes);
    }
  }

  [Test]
  public void TheLlvmAssemblerAndDecoderAgreeOnAnIndexedRead() {
    using var scratch = new ScratchDirectory();
    var source = Path.Combine(scratch.Path, "bytes.txt");
    File.WriteAllText(source, "0x8b 0x44 0x24 0x04\n");
    var llvm = Run("llvm-mc", "--triple=i386-unknown-linux-gnu", "--disassemble", "--output-asm-variant=1", "--print-imm-hex", "--show-encoding", source);
    var parts = llvm.Split('#', 2);
    var instruction = new X86Decoder().Decode([0x8b, 0x44, 0x24, 0x04], 0, X86Mode.Protected32).Instruction!;
    Assert.That(Normalize(instruction.ToString(), instruction), Is.EqualTo(Normalize(parts[0].Trim(), instruction)));
    Assert.That(parts[1], Does.Contain("encoding: [0x8b,0x44,0x24,0x04]"));
  }

  [Test]
  public void DiscoveryFindsTheCallAndReturnInRealElf32Code() {
    using var scratch = new ScratchDirectory();
    var imagePath = Path.Combine(scratch.Path, "calls.elf");
    Run(Python, Path.Combine(_tools, "build-fixture.py"), Path.Combine(_fixtures, "discovery.s"),
      "--triple", "i386-unknown-linux-gnu", "--output", imagePath);
    var loaded = ImageBuilder.Load(imagePath, null);
    Assert.That(loaded.Problems, Is.Empty);
    var image = loaded.Value!.Image;
    var report = Discovery.Run(loaded.Value, new X86Decoder(), null);
    Assert.That(report.Diagnostics, Is.Empty);
    var entry = image.Symbols.Single(symbol => symbol.Name == "entry");
    var leaf = image.Symbols.Single(symbol => symbol.Name == "leaf");
    Assert.That(report.Functions.Select(function => function.Entry), Is.EquivalentTo(new[] { entry.Address, leaf.Address }));
    var decoder = new X86Decoder();
    var sink = new Polypiler.Core.DiagnosticBag();
    Assert.That(decoder.Disassemble(image, entry.Address, image.Mode, sink)!.Targets, Is.EqualTo(new[] { leaf.Address }));
    Assert.That(decoder.Disassemble(image, leaf.Address + 5, image.Mode, sink)!.Flow, Is.EqualTo(FlowKind.Return));
    Assert.That(sink.Items, Is.Empty);
  }

  private static string Normalize(string text, X86Instruction instruction) {
    var normalized = text.Trim().ToLowerInvariant().Replace(" ptr", "", StringComparison.Ordinal);
    if (instruction.Group is "string" or "io-string" && instruction.AddressBits == 32) {
      // LLVM spells the implicit ESI/EDI operands and writes REPE as rep; the decoder's text omits default operands.
      var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
      var repeat = words[0] is "rep" or "repe" or "repne" ? (words[0] == "repne" ? "repne " : "rep ") : "";
      normalized = repeat + words[repeat.Length == 0 ? 0 : 1];
    }
    normalized = ScaleFirst().Replace(normalized, "$2*$1");
    normalized = SegmentOutside().Replace(normalized, "[$1:");
    normalized = Space().Replace(normalized, " ");
    normalized = normalized.Split(' ', 2) switch {
      ["pushal"] => "pushad",
      ["popal"] => "popad",
      ["ljmp", var far] => "jmp " + far.Replace(", ", ":", StringComparison.Ordinal),
      ["lcall", var far] => "call " + far.Replace(", ", ":", StringComparison.Ordinal),
      ["lgdtd", var address] => "lgdt fword " + address,
      [("lds" or "les" or "lfs" or "lgs" or "lss") and var mnemonic, var address] when !address.Contains("fword", StringComparison.Ordinal)
        => mnemonic + " " + address.Replace(", ", ", fword ", StringComparison.Ordinal),
      ["xchg", var exchange] => "xchg " + string.Join(",", exchange.Split(',').Select(value => value.Trim()).Order(StringComparer.Ordinal)),
      ["xlatb"] => "xlatb byte [ebx+al]",
      [("aad" or "aam") and var bcd] => bcd + " 0xa",
      ["bound", var bounds] => "bound " + bounds.Replace("dword", "qword", StringComparison.Ordinal),
      _ => normalized
    };
    if (instruction.Bytes[0] == 0xd1 && !normalized.Contains(','))
      normalized += ", 0x1";
    if (instruction.Operands.LastOrDefault() is X86Operand.Immediate { Bits: var bits } && normalized.Contains(", -0x", StringComparison.Ordinal))
      normalized = NegativeImmediate().Replace(normalized, match => {
        var magnitude = ulong.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        return ", 0x" + (unchecked(0UL - magnitude) & mask).ToString("x", CultureInfo.InvariantCulture);
      });
    normalized = HexNumber().Replace(normalized, match =>
      "0x" + ulong.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString("x", CultureInfo.InvariantCulture));
    return normalized.Replace(" ", "", StringComparison.Ordinal);
  }

  private static byte[] ParseBytes(string value) => Convert.FromHexString(value.Replace(" ", "", StringComparison.Ordinal));
  private static string Python => OperatingSystem.IsWindows() ? "python" : "python3";

  private static string Run(string tool, params string[] args) {
    var process = new ProcessRunner().Run([tool, .. args], TimeSpan.FromSeconds(45));
    Assert.That(process.TimedOut, Is.False, tool);
    Assert.That(process.ExitCode, Is.Zero, process.StandardError);
    return process.StandardOutput;
  }

  [GeneratedRegex(@"(\d+)\*([a-z][a-z0-9]*)")]
  private static partial Regex ScaleFirst();

  [GeneratedRegex(@"\b(cs|ds|es|ss|fs|gs):\[")]
  private static partial Regex SegmentOutside();

  [GeneratedRegex(@"\s+")]
  private static partial Regex Space();

  [GeneratedRegex(@", -0x([a-f0-9]+)$")]
  private static partial Regex NegativeImmediate();

  [GeneratedRegex(@"0x([a-f0-9]+)")]
  private static partial Regex HexNumber();

  private sealed class ScratchDirectory : IDisposable {

    public string Path { get; } = Directory.CreateTempSubdirectory("polypiler-x86-").FullName;

    public void Dispose() => Directory.Delete(this.Path, recursive: true);

  }

}
