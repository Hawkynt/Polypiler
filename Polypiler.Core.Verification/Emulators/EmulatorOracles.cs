using System;
using System.Collections.Concurrent;
using Polypiler.Core.MachineSemantics.Tracing;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>
/// The emulator oracles by ISA (#1023): where the vector-regeneration tooling and the <c>recover</c>
/// command find the independent machine of a fixture's <c>isa</c>. Whoever builds a runner registers
/// the oracles over it; a later registration for an ISA replaces an earlier one.
/// </summary>
public static class EmulatorOracles {

  private static readonly ConcurrentDictionary<string, IEmulatorOracle> _oracles = new(StringComparer.Ordinal);

  /// <summary>Registers an oracle for its <see cref="IEmulatorOracle.Isa"/>.</summary>
  /// <param name="oracle">The oracle.</param>
  public static void Register(IEmulatorOracle oracle) {
    ArgumentNullException.ThrowIfNull(oracle);
    _oracles[oracle.Isa] = oracle;
  }

  /// <summary>The oracle registered for an ISA.</summary>
  /// <param name="isa">The ISA, for example <c>mos6502</c>.</param>
  /// <returns>The oracle, or <see langword="null"/> when none is registered.</returns>
  public static IEmulatorOracle? ForIsa(string isa) {
    ArgumentNullException.ThrowIfNull(isa);
    return _oracles.TryGetValue(isa, out var oracle) ? oracle : null;
  }

}
