using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics.Interpreter;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// Test design 2 of #1027: every instruction of the core set against the published single-step vectors of
/// SingleStepTests/65x02 (MIT), the sample of 200 cases per opcode that <c>tests/fixtures/retro/singlestep.lock</c>
/// pins. Each case starts from its initial registers, status byte and RAM, steps one instruction through
/// MachineIR and must reach the final <c>PC</c>, <c>A X Y SP</c>, the six flags and every RAM byte the case
/// names. The vectors are hardware-validated and independent of Polypiler; bus cycles are not compared.
/// </summary>
[TestFixture]
public sealed class SingleStepVectorTests {

  private static readonly string _directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "singlestep", "6502");

  /// <summary>The state of one side of a case.</summary>
  public sealed record CpuState(
    [property: JsonPropertyName("pc")] ushort Pc, [property: JsonPropertyName("s")] byte S, [property: JsonPropertyName("a")] byte A,
    [property: JsonPropertyName("x")] byte X, [property: JsonPropertyName("y")] byte Y, [property: JsonPropertyName("p")] byte P,
    [property: JsonPropertyName("ram")] int[][] Ram);

  /// <summary>One published case.</summary>
  public sealed record Case([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("initial")] CpuState Initial, [property: JsonPropertyName("final")] CpuState Final);

  /// <summary>The opcodes of the core set: the documented ones without <c>ADC</c> and <c>SBC</c>.</summary>
  public static IEnumerable<string> Opcodes()
    => Enumerable.Range(0, 256).Where(opcode => OpcodeTable.Lookup((byte)opcode) is { Mnemonic: not (Mnemonic.ADC or Mnemonic.SBC) }).Select(opcode => opcode.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));

  /// <summary>Measurement: the sample holds a file of 200 cases for each of the 135 opcodes and nothing else.</summary>
  [Test]
  public void TheSampleCoversEveryOpcodeOfTheCoreSet() {
    var opcodes = Opcodes().ToList();
    Assert.That(opcodes, Has.Count.EqualTo(135));
    Assert.That(Directory.EnumerateFiles(_directory, "*.json").Select(Path.GetFileNameWithoutExtension).Order(), Is.EqualTo(opcodes));
  }

  /// <summary>Test design 2: the 200 cases of one opcode.</summary>
  [TestCaseSource(nameof(Opcodes))]
  public void EveryCaseReachesItsFinalState(string opcode) {
    var cases = JsonSerializer.Deserialize<Case[]>(File.ReadAllText(Path.Combine(_directory, opcode + ".json")))!;
    Assert.That(cases, Has.Length.EqualTo(200));
    foreach (var each in cases)
      Check(each);
  }

  private static void Check(Case vector) {
    var (initial, final) = (vector.Initial, vector.Final);
    var state = Mos6502Stepper.State(initial.Pc, initial.S, initial.A, initial.X, initial.Y, initial.P);
    foreach (var cell in initial.Ram)
      state.Memory.Write((ulong)cell[0], (byte)cell[1]);

    var step = Mos6502Stepper.Step(state);
    var outcome = step.Fragment.Flow == Core.MachineSemantics.Ports.FlowKind.Trap ? TraceOutcome.Trapped : TraceOutcome.Returned;
    var actual = new {
      Outcome = step.Execution.Trace.Outcome, Pc = state.Register("PC"), S = state.Register("SP"), A = state.Register("A"), X = state.Register("X"), Y = state.Register("Y"),
      P = Mos6502Stepper.Status(state), Ram = final.Ram.Select(cell => $"{cell[0]:X4}={state.Memory.Read((ulong)cell[0]):X2}").ToArray()
    };
    var expected = new {
      Outcome = outcome, Pc = (ulong?)final.Pc, S = (ulong?)final.S, A = (ulong?)final.A, X = (ulong?)final.X, Y = (ulong?)final.Y,
      P = StatusByte.Pack(StatusByte.Unpack(final.P), false), Ram = final.Ram.Select(cell => $"{cell[0]:X4}={cell[1]:X2}").ToArray()
    };
    Assert.That(JsonSerializer.Serialize(actual), Is.EqualTo(JsonSerializer.Serialize(expected)), () => $"case '{vector.Name}'\n{string.Join("\n", step.Execution.Diagnostics)}");
  }

}
