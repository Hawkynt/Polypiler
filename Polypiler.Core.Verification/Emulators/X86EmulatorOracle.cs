using System;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>
/// The x86 reference of PRD §23.1 (#941): the original bytes, run by <c>qemu-i386 -cpu max</c> in the
/// isolated runner, one process per vector, inside the harness of <see cref="X86OracleHarness"/>. As an
/// <see cref="IEmulatorOracle"/> it runs a machine image; bound to a fixture with <see cref="Bind"/> it
/// is the <c>emulator</c> verification oracle of that fixture. With <c>POLYPILER_NATIVE_ORACLE=1</c> on
/// an x86 Linux host each harness program also runs directly, and a capture that differs is
/// <c>PLY3732</c>.
/// </summary>
public sealed class X86EmulatorOracle : IEmulatorOracle, IVerificationOracle {

  /// <summary>The environment variable that turns the native cross-check on with the value <c>1</c>.</summary>
  public const string NativeVariable = "POLYPILER_NATIVE_ORACLE";

  /// <summary>The processor mode of an image the oracle runs.</summary>
  public const string Mode = "protected32";

  private readonly ICrossLanguageRunner _runner;
  private readonly X86OracleHarness _harness;
  private readonly bool _native;
  private readonly X86OracleRequest? _fixture;

  /// <summary>Creates an oracle over the isolated runner.</summary>
  /// <param name="runner">The runner.</param>
  /// <param name="limits">The limits of each build and run, or the repository defaults.</param>
  /// <param name="native">Whether to cross-check natively; by default when <see cref="NativeVariable"/> is <c>1</c> on an x86 Linux host.</param>
  public X86EmulatorOracle(ICrossLanguageRunner runner, RunLimits? limits = null, bool? native = null)
    : this(runner ?? throw new ArgumentNullException(nameof(runner)), new X86OracleHarness(limits), native ?? NativeHost(Environment.GetEnvironmentVariable(NativeVariable)), null) { }

  private X86EmulatorOracle(ICrossLanguageRunner runner, X86OracleHarness harness, bool native, X86OracleRequest? fixture) {
    this._runner = runner;
    this._harness = harness;
    this._native = native;
    this._fixture = fixture;
  }

  /// <inheritdoc />
  public string Isa => "x86";

  /// <inheritdoc />
  public string Id => X86OracleHarness.Producer;

  /// <inheritdoc />
  public OracleKind Kind => OracleKind.Emulator;

  /// <inheritdoc />
  public string Producer => X86OracleHarness.Producer;

  /// <inheritdoc />
  public string? ReferenceFile => (this._fixture?.Code as X86AssemblySource)?.Path;

  /// <summary>Whether the native cross-check runs.</summary>
  public bool Native => this._native;

  /// <summary>Whether a host runs the cross-check: the variable is <c>1</c> and the host is x86 or x64 Linux.</summary>
  /// <param name="variable">The value of <see cref="NativeVariable"/>.</param>
  public static bool NativeHost(string? variable)
    => variable == "1" && OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.X86;

  /// <summary>The oracle as the verification oracle of one fixture.</summary>
  /// <param name="fixture">The fixture.</param>
  public X86EmulatorOracle Bind(X86OracleRequest fixture) => new(this._runner, this._harness, this._native, fixture ?? throw new ArgumentNullException(nameof(fixture)));

  /// <inheritdoc />
  public ImmutableArray<ObservableTrace> Run(MachineVectorFile vectors, EmulatorProgram program, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(vectors);
    ArgumentNullException.ThrowIfNull(program);
    ArgumentNullException.ThrowIfNull(sink);
    if (program.Mode != Mode) {
      sink.Report(Diagnostic.Create(OracleDiagnostics.OracleFailed, null, this.Id, vectors.Fixture, $"the x86 oracle runs mode {Mode}, not '{program.Mode}'"));
      return [];
    }

    var shape = vectors.Vectors.Any(vector => vector.Call is not null) ? HarnessShape.Call : HarnessShape.Snippet;
    return this.Run(new(vectors.Fixture, new X86Image(program.Image, program.LoadAddress, program.Entry), shape, vectors), sink);
  }

  /// <summary>Runs every vector of a request.</summary>
  /// <param name="request">The request.</param>
  /// <param name="sink">Receives what went wrong.</param>
  /// <returns>One trace per vector in vector order, or none when any vector failed.</returns>
  public ImmutableArray<ObservableTrace> Run(X86OracleRequest request, IDiagnosticSink sink) => this.RunAsync(request, sink).GetAwaiter().GetResult();

  /// <summary>Runs every vector of a request.</summary>
  /// <param name="request">The request.</param>
  /// <param name="sink">Receives what went wrong.</param>
  /// <param name="cancellationToken">Ends the runs.</param>
  /// <returns>One trace per vector in vector order, or none when any vector failed.</returns>
  public async Task<ImmutableArray<ObservableTrace>> RunAsync(X86OracleRequest request, IDiagnosticSink sink, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(sink);
    if (X86OracleHarness.Validate(request) is { } problem) {
      sink.Report(problem);
      return [];
    }

    var traces = ImmutableArray.CreateBuilder<ObservableTrace>(request.Vectors.Vectors.Length);
    foreach (var vector in request.Vectors.Vectors) {
      var emulated = await this._runner.RunAsync(this._harness.Build(request, vector), cancellationToken).ConfigureAwait(false);
      if (X86OracleHarness.Parse(emulated, request, vector, sink) is not { } trace)
        return [];

      if (this._native) {
        var native = await this._runner.RunAsync(this._harness.Build(request, vector, native: true), cancellationToken).ConfigureAwait(false);
        if (Difference(emulated, native) is { } difference) {
          sink.Report(Diagnostic.Create(X86OracleDiagnostics.NativeDiffers, null, request.FixtureId, vector.Name, difference));
          return [];
        }
      }

      traces.Add(trace);
    }

    return traces.MoveToImmutable();
  }

  /// <inheritdoc />
  public async Task<OracleResult> EvaluateAsync(OracleRequest request, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(request);
    if (this._fixture is not { } fixture)
      return OracleResult.Failed(this.Id, request.FixtureId, "the oracle is bound to no fixture");

    var vectors = fixture.Vectors;
    var selected = ImmutableArray.CreateBuilder<MachineVector>(request.Vectors.Count);
    foreach (var vector in request.Vectors) {
      var match = vectors.Vectors.FirstOrDefault(candidate => MachineVectorCodec.EncodeInput(candidate).AsSpan().SequenceEqual(vector.Input));
      if (match is null)
        return OracleResult.Failed(this.Id, request.FixtureId, $"vector '{vector.Name}' is no vector of '{vectors.Fixture}'");
      selected.Add(match);
    }

    var file = new MachineVectorFile(vectors.Fixture, vectors.Isa, vectors.Provenance, vectors.Observe, vectors.Limits, selected.ToImmutable());
    var sink = new DiagnosticBag();
    var traces = await this.RunAsync(fixture with { Vectors = file }, sink, cancellationToken).ConfigureAwait(false);
    return sink.Items.Count > 0 ? new([], [.. sink.Items]) : new([.. traces.Select(trace => MachineVectorCodec.EncodeTrace(trace, vectors.Observe))], []);
  }

  /// <summary>How a native run differs from the emulated one, or <see langword="null"/> when it does not.</summary>
  /// <param name="emulated">The emulated run.</param>
  /// <param name="native">The native run.</param>
  public static string? Difference(RunResult emulated, RunResult native) {
    ArgumentNullException.ThrowIfNull(emulated);
    ArgumentNullException.ThrowIfNull(native);
    if (native.Outcome != emulated.Outcome)
      return $"the native run ended with {native.Outcome}, the emulated one with {emulated.Outcome}";
    if (native.ExitCode != emulated.ExitCode)
      return $"the native run exited with {native.ExitCode}, the emulated one with {emulated.ExitCode}";
    if (!native.Stdout.Span.SequenceEqual(emulated.Stdout.Span))
      return $"the native capture is {Text(native)}, the emulated one {Text(emulated)}";
    return null;
  }

  private static string Text(RunResult result) => "'" + System.Text.Encoding.ASCII.GetString(result.Stdout.Span).TrimEnd('\n').Replace("\n", " | ", StringComparison.Ordinal) + "'";

}
