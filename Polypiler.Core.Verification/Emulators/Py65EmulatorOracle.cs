using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Oracles;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>
/// The <c>emulator</c> verification oracle of a 6502 machine fixture (#1023): each requested vector -
/// a vector of the fixture's machine vector file, recognised by its input bytes
/// (<see cref="MachineVectorCodec.EncodeInput"/>) - is run by the <see cref="Py65Oracle"/>, and its
/// output is the trace as the file's projection observes it (<see cref="MachineVectorCodec.EncodeTrace"/>).
/// </summary>
/// <param name="id">The oracle's name in a diagnostic.</param>
/// <param name="oracle">The emulator.</param>
/// <param name="vectors">The fixture's vector file.</param>
/// <param name="program">The routine.</param>
public sealed class Py65EmulatorOracle(string id, Py65Oracle oracle, MachineVectorFile vectors, EmulatorProgram program) : IVerificationOracle {

  private readonly Py65Oracle _oracle = oracle ?? throw new ArgumentNullException(nameof(oracle));
  private readonly MachineVectorFile _vectors = vectors ?? throw new ArgumentNullException(nameof(vectors));
  private readonly EmulatorProgram _program = program ?? throw new ArgumentNullException(nameof(program));

  /// <inheritdoc />
  public string Id { get; } = id ?? throw new ArgumentNullException(nameof(id));

  /// <inheritdoc />
  public OracleKind Kind => OracleKind.Emulator;

  /// <inheritdoc />
  public string Producer => Py65Oracle.ProducerName;

  /// <summary>The image the routine was loaded from, if it came from a file.</summary>
  public string? ReferenceFile { get; init; }

  /// <inheritdoc />
  public async Task<OracleResult> EvaluateAsync(OracleRequest request, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(request);
    var selected = ImmutableArray.CreateBuilder<MachineVector>(request.Vectors.Count);
    foreach (var vector in request.Vectors) {
      var match = this._vectors.Vectors.FirstOrDefault(candidate => MachineVectorCodec.EncodeInput(candidate).AsSpan().SequenceEqual(vector.Input));
      if (match is null)
        return OracleResult.Failed(this.Id, request.FixtureId, $"vector '{vector.Name}' is no vector of '{this._vectors.Fixture}'");

      selected.Add(match);
    }

    var file = new MachineVectorFile(this._vectors.Fixture, this._vectors.Isa, this._vectors.Provenance, this._vectors.Observe, this._vectors.Limits, selected.ToImmutable());
    var sink = new DiagnosticBag();
    var traces = await this._oracle.RunAsync(file, this._program, sink, cancellationToken).ConfigureAwait(false);
    if (sink.Items.Count > 0)
      return new([], [.. sink.Items]);

    return new([.. traces.Select(trace => MachineVectorCodec.EncodeTrace(trace, this._vectors.Observe))], []);
  }

}
