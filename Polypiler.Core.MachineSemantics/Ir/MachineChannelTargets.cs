using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.MachineSemantics;

/// <summary>What a MachineIR effect channel is in the tree IR's effect model.</summary>
/// <param name="Place">The place an access of the channel touches; none for <c>Trap</c>, which is no storage.</param>
/// <param name="IsVolatile">Whether every access of it is a volatile access (#146): a device register.</param>
/// <param name="IsBarrier">Whether a write of it is a barrier to every access: a write into code, whose instructions change.</param>
/// <param name="Traps">Whether it stands for a trap rather than for storage.</param>
public sealed record MachineChannelTarget(IrPlace? Place, bool IsVolatile = false, bool IsBarrier = false, bool Traps = false);

/// <summary>
/// The one table from MachineIR's effect channels (<see cref="MachineEffects"/>,
/// <see cref="Regions.MemoryChannels"/>) to the targets of the tree IR's effects (ADR 0012 §5). The machine
/// lifter gives the IR operations it makes these targets; a channel without a row is refused, so a new
/// channel cannot reach the IR unnoticed.
/// </summary>
public static class MachineChannelTargets {

  /// <summary>The target of a channel.</summary>
  /// <param name="channel">The channel, as <see cref="MachineEffects"/> and <see cref="Regions.MemoryChannels"/> spell it.</param>
  /// <param name="isLocal">Whether the channel is an allocation the region classifier proved private to the function (<see cref="Regions.MemoryClass.ProvenLocal"/>).</param>
  /// <returns>Its target.</returns>
  /// <exception cref="ArgumentException">The channel has no row.</exception>
  public static MachineChannelTarget Of(string channel, bool isLocal = false) {
    ArgumentNullException.ThrowIfNull(channel);
    if (channel == MachineEffects.Trap)
      return new(null, Traps: true);
    if (channel == MachineEffects.UnknownMemory)
      return new(IrResources.Of(IrResourceKind.Memory, IrResources.UnknownMemory));
    // A register or a flag is state of the machine (ADR 0016 §3): no variable of the lifted function.
    if (After(channel, "Machine.Registers:") is { } register)
      return new(new IrPlace(IrPlaceKind.Machine, "Registers:" + register));
    if (After(channel, "Machine.Flags:") is { } flag)
      return new(new IrPlace(IrPlaceKind.Machine, "Flags:" + flag));
    if (After(channel, "Memory.ExecutableWrite:") is { } code)
      return new(IrResources.Of(IrResourceKind.Memory, code), IsBarrier: true);
    if (After(channel, "Memory:") is { } region)
      return new(isLocal ? new IrPlace(IrPlaceKind.Local, region) : IrResources.Of(IrResourceKind.Memory, region));
    if (channel == "Device:console")
      return new(IrResources.Of(IrResourceKind.ConsoleOut));
    if (After(channel, "Device:") is { } device)
      return new(IrResources.Of(IrResourceKind.Device, device), IsVolatile: true);
    if (After(channel, "Runtime.State:") is not null)
      return new(IrResources.Of(IrResourceKind.Process));

    throw new ArgumentException($"The MachineIR channel '{channel}' has no target in the IR's effects.", nameof(channel));
  }

  /// <summary>What follows a prefix of a channel, where something does; <see langword="null"/> otherwise.</summary>
  private static string? After(string channel, string prefix)
    => channel.Length > prefix.Length && channel.StartsWith(prefix, StringComparison.Ordinal) ? channel[prefix.Length..] : null;

}
