using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>Runs raw x86-64 snippets under QEMU and captures the projected integer machine state.</summary>
public sealed class X64SnippetOracle : IEmulatorOracle {

  private const int ByteLimit = 512;
  private const ulong Address = 0x500000;

  private readonly ICrossLanguageRunner _runner;
  private readonly RunLimits _limits;

  /// <summary>Creates an oracle with the existing isolated process runner.</summary>
  /// <param name="runner">The runner that enforces process limits and isolation.</param>
  /// <param name="limits">Process budgets, or the repository defaults.</param>
  public X64SnippetOracle(ICrossLanguageRunner runner, RunLimits? limits = null) {
    this._runner = runner ?? throw new ArgumentNullException(nameof(runner));
    this._limits = limits ?? RunLimits.Default;
  }

  /// <inheritdoc />
  public string Isa => "x64";

  /// <inheritdoc />
  public ImmutableArray<ObservableTrace> Run(MachineVectorFile vectors, EmulatorProgram program, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(vectors);
    ArgumentNullException.ThrowIfNull(program);
    ArgumentNullException.ThrowIfNull(sink);
    if (this.Validate(vectors, program) is { } reason) {
      Report(sink, vectors.Fixture, reason);
      return [];
    }

    var traces = ImmutableArray.CreateBuilder<ObservableTrace>(vectors.Vectors.Length);
    var bytes = program.Image.ToArray();
    foreach (var vector in vectors.Vectors) {
      var result = this._runner.RunAsync(this.Plan(bytes, vector.Initial)).GetAwaiter().GetResult();
      foreach (var diagnostic in result.Diagnostics)
        sink.Report(diagnostic);

      if (result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        return [];
      if (result.Isolation != IsolationLevel.Isolated || result.Outcome != RunOutcome.Completed || result.ExitCode != 0) {
        Report(sink, vectors.Fixture, $"vector '{vector.Name}' did not reach capture in an isolated process (outcome {result.Outcome}, exit {result.ExitCode})");
        return [];
      }

      if (X64SnippetAssembly.Capture(result.Stdout.Span, vectors.Observe) is not { } trace) {
        Report(sink, vectors.Fixture, $"vector '{vector.Name}' returned an incomplete or overlong register capture");
        return [];
      }

      traces.Add(trace);
    }

    return traces.MoveToImmutable();
  }

  private RunPlan Plan(byte[] bytes, MachineSnapshot snapshot) => new(
    new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) {
      ["wrapper.s"] = X64SnippetAssembly.Wrapper(snapshot),
      ["snippet.bin"] = bytes
    },
    [new("clang", "--target=x86_64-unknown-linux-gnu", "-c", "wrapper.s", "-o", "wrapper.o"),
      new("lld", "-m", "elf_x86_64", "-static", "-nostdlib", "--entry=_start", "--build-id=none", "--section-start=.snippet=0x500000", "-o", "snippet.elf", "wrapper.o")],
    new("qemu-user", "-cpu", "max", "snippet.elf"), this._limits, TrustLevel.Untrusted);

  private string? Validate(MachineVectorFile file, EmulatorProgram program) {
    if (file.Isa != this.Isa || program.Mode != "long64")
      return "the snippet oracle requires the x64 profile in long64 mode";
    if (program.LoadAddress != Address || program.Entry != Address)
      return "the snippet must load and enter at 0x500000";
    if (program.Image.Length is < 1 or > ByteLimit)
      return $"the snippet must contain 1 through {ByteLimit} bytes";
    if (file.Observe.Cycles || file.Limits?.MaxCycles is not null)
      return "the snippet oracle does not count cycles";
    if (file.Limits?.MaxSteps is not null)
      return "the snippet oracle does not count instructions";
    if (!file.Observe.EventKinds.IsEmpty || !file.Observe.Memory.IsEmpty)
      return "the snippet oracle does not observe memory or events";
    if (file.Observe.Registers.FirstOrDefault(register => !X64SnippetAssembly.HasRegister(register)) is { } register)
      return $"register '{register}' is outside the snippet profile";
    if (file.Observe.Flags.FirstOrDefault(flag => !X64SnippetAssembly.HasFlag(flag)) is { } flag)
      return $"flag '{flag}' is outside the snippet profile";

    foreach (var vector in file.Vectors) {
      if (vector.Call is not null)
        return $"vector '{vector.Name}' specifies an ABI call";
      if (!vector.Initial.Memory.IsEmpty)
        return $"vector '{vector.Name}' specifies initial memory";
      if (vector.Initial.Registers.Keys.FirstOrDefault(name => !X64SnippetAssembly.HasRegister(name)) is { } initialRegister)
        return $"vector '{vector.Name}' has an unsupported initial register '{initialRegister}'";
      if (vector.Initial.Flags.FirstOrDefault(pair => !X64SnippetAssembly.HasFlag(pair.Key) || pair.Value is null).Key is { } initialFlag)
        return $"vector '{vector.Name}' requires a supported, defined initial flag '{initialFlag}'";
    }

    return null;
  }

  private static void Report(IDiagnosticSink sink, string fixture, string reason)
    => sink.Report(Diagnostic.Create(OracleDiagnostics.OracleFailed, null, "qemu-user", fixture, reason));

}
