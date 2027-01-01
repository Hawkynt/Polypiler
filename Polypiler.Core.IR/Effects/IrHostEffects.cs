using System;
using System.Collections.Generic;

namespace Polypiler.Core.IR;

/// <summary>
/// What each host operation touches (ADR 0012 decision 4), one row per <see cref="IrHostOp"/>. An
/// operation without a row is refused by the verifier, so no operation the IR defines falls to the worst
/// case.
/// </summary>
public static class IrHostEffects {

  private static readonly IrPlace _environment = IrResources.Of(IrResourceKind.Environment);
  private static readonly IrPlace _files = IrResources.Of(IrResourceKind.FileSystem);
  private static readonly IrPlace _clock = IrResources.Of(IrResourceKind.Clock);
  private static readonly IrPlace _random = IrResources.Of(IrResourceKind.Random);
  private static readonly IrPlace _digests = IrResources.Of(IrResourceKind.Digest);

  private static readonly IrEffects _environmentRead = Reading(_environment);
  private static readonly IrEffects _filesRead = Reading(_files);
  private static readonly IrEffects _filesChanged = new() { Reads = Set(_files), Writes = Set(_files), MayTrap = true };
  private static readonly IrEffects _filesWritten = new() { Writes = Set(_files), MayTrap = true };

  /// <summary>A line written to standard output, as <see cref="IrWriteLine"/> writes it.</summary>
  public static IrEffects ConsoleOutput { get; } = Writing(IrResources.Of(IrResourceKind.ConsoleOut));

  private static readonly Dictionary<IrHostOp, Func<IrHost, IrEffects>> _rows = new() {
    [IrHostOp.Arguments] = _ => _environmentRead with { Allocates = true },
    [IrHostOp.Environment] = _ => _environmentRead,
    [IrHostOp.Platform] = _ => _environmentRead,
    [IrHostOp.WriteOutput] = _ => ConsoleOutput,
    [IrHostOp.WriteError] = _ => Writing(IrResources.Of(IrResourceKind.ConsoleErr)),
    // The exit is a barrier and never completes.
    [IrHostOp.Exit] = _ => Writing(IrResources.Of(IrResourceKind.Process)) with { MayNotTerminate = true },
    // A file opened for writing is created or emptied; the handle is a new object either way.
    [IrHostOp.Open] = open => (open.File!.Mode == IrHostMode.Read ? _filesRead with { MayTrap = true } : _filesChanged) with { Allocates = true },
    // A read moves the position of the handle.
    [IrHostOp.Read] = _ => _filesChanged,
    [IrHostOp.ReadLine] = _ => _filesChanged,
    [IrHostOp.WriteFile] = _ => _filesWritten,
    [IrHostOp.Close] = _ => _filesWritten,
    [IrHostOp.Remove] = _ => _filesWritten,
    [IrHostOp.Exists] = _ => _filesRead,
    [IrHostOp.WallClock] = _ => Reading(_clock),
    [IrHostOp.MonotonicClock] = _ => Reading(_clock),
    // The offset of an instant is a function of the instant and of the zone the environment sets.
    [IrHostOp.LocalOffset] = _ => _environmentRead,
    // So are the DST flag and the abbreviation of its zone type (#2077).
    [IrHostOp.LocalIsDst] = _ => _environmentRead,
    [IrHostOp.LocalAbbreviation] = _ => _environmentRead,
    // A sleep moves both clocks: no read of a clock crosses it.
    [IrHostOp.Sleep] = _ => Writing(_clock),
    // Standard input as a handle (#1844): a new object over the console's input; its reads are those of a file.
    [IrHostOp.Input] = _ => Reading(IrResources.Of(IrResourceKind.ConsoleIn)) with { Allocates = true },
    // The program's full path (#1874), fixed for the run as the arguments are.
    [IrHostOp.Program] = _ => _environmentRead,
    // The directories (#1942): a missing or busy one traps; a listing is a new list.
    [IrHostOp.MakeDirectory] = _ => _filesWritten,
    [IrHostOp.RemoveDirectory] = _ => _filesWritten,
    [IrHostOp.List] = _ => _filesRead with { Allocates = true, MayTrap = true },
    [IrHostOp.Size] = _ => _filesRead with { MayTrap = true },
    // A random number reads and moves the state of the source (#2574): two draws neither merge nor swap with another.
    [IrHostOp.Random] = _ => new() { Reads = Set(_random), Writes = Set(_random) },
    [IrHostOp.SecureRandomBytes] = _ => new() { Reads = Set(_random), Writes = Set(_random) },
    // The status of a path (#2720): a test of a directory never traps, the time of a missing path does.
    [IrHostOp.IsDirectory] = _ => _filesRead,
    [IrHostOp.Modified] = _ => _filesRead with { MayTrap = true },
    [IrHostOp.Rename] = _ => _filesWritten,
    // The working directory is fixed for the run, as no operation of the IR changes it.
    [IrHostOp.WorkingDirectory] = _ => _environmentRead,
    // A file opened or created as a stream (#2745) is a new object, as one opened as a handle is.
    [IrHostOp.StreamOpen] = _ => _filesRead with { MayTrap = true, Allocates = true },
    [IrHostOp.StreamCreate] = _ => _filesChanged with { Allocates = true },
    // A digest (#2993) is a new object; an update and a finish read and change what it has hashed, and an update of a range outside its array traps.
    [IrHostOp.DigestNew] = _ => new() { Allocates = true },
    [IrHostOp.DigestUpdate] = _ => new() { Reads = Set(_digests), Writes = Set(_digests), MayTrap = true },
    [IrHostOp.DigestFinish] = _ => new() { Reads = Set(_digests), Writes = Set(_digests), Allocates = true }
  };

  /// <summary>Whether an operation has its row.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> when the table declares what it touches.</returns>
  public static bool Declares(IrHostOp op) => _rows.ContainsKey(op);

  /// <summary>What an operation touches itself, its operands aside.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>Its row; the worst case for an operation without one, which the verifier refuses.</returns>
  public static IrEffects Of(IrHost operation) {
    ArgumentNullException.ThrowIfNull(operation);
    return _rows.TryGetValue(operation.Op, out var row) ? row(operation) : IrEffects.Unknown;
  }

  private static IrEffects Reading(IrPlace place) => new() { Reads = Set(place) };

  private static IrEffects Writing(IrPlace place) => new() { Writes = Set(place) };

  private static HashSet<IrPlace> Set(IrPlace place) => [place];

}
