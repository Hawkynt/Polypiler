using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.MachineSemantics.Regions;

namespace Polypiler.Core.MachineSemantics.Profiles;

/// <summary>A named address where execution may start.</summary>
/// <param name="Name">The name, such as the routine's label.</param>
/// <param name="Address">The address.</param>
public sealed record EntryPoint(string Name, ushort Address);

/// <summary>What the caller promises about the machine at an entry point.</summary>
/// <param name="StackPointer">The value of the stack pointer <c>S</c>.</param>
/// <param name="Decimal">The decimal flag <c>D</c>, or <see langword="null"/> when the caller promises nothing.</param>
public sealed record InitialState(byte StackPointer, bool? Decimal);

/// <summary>A routine outside the image, such as a KERNAL entry, that code of the image may call.</summary>
/// <param name="Name">The name, such as <c>CHROUT</c>.</param>
/// <param name="Address">The address the code calls.</param>
/// <param name="Reads">The registers it reads, such as <c>A</c>, or <c>none</c>.</param>
/// <param name="Writes">The registers it writes, or <c>none</c>.</param>
/// <param name="Effect">Its effect, such as <c>Device:screen</c>.</param>
public sealed record ExternalRoutine(string Name, ushort Address, string Reads, string Writes, string Effect);

/// <summary>Zero-page cells the image may use freely, <paramref name="Start"/> to <paramref name="End"/> inclusive.</summary>
/// <param name="Start">The first cell.</param>
/// <param name="End">The last cell.</param>
public sealed record ZeroPageSpan(byte Start, byte End) {

  /// <summary>The number of cells.</summary>
  public int Count => this.End - this.Start + 1;

}

/// <summary>A named range of I/O ports, <paramref name="Start"/> to <paramref name="End"/> inclusive, such as a Z80 machine's devices (#1052).</summary>
/// <param name="Name">The name, such as <c>ula</c>.</param>
/// <param name="Start">The first port.</param>
/// <param name="End">The last port.</param>
public sealed record PortRange(string Name, ushort Start, ushort End);

/// <summary>
/// The platform profile of a 6502 image (#1024): where it loads, where execution starts, which addresses
/// are RAM, ROM, stack or hardware, what holds at entry, which routines outside the image it may call and
/// which zero-page cells it may use. A byte file states none of this; it is always given, never guessed.
/// The CPU's registers and flags are not part of it: they are the ISA profile of the CPU.
/// </summary>
/// <param name="Id">The profile's name.</param>
/// <param name="Cpu">The CPU, such as <c>mos6502</c>.</param>
/// <param name="LoadAddress">Where a raw image loads, or <see langword="null"/> when the image or the caller says.</param>
/// <param name="EntryPoints">Where execution may start; a built-in platform profile lists none, the caller adds them.</param>
/// <param name="Regions">The address map, as ranges of the 16-bit address space that do not overlap.</param>
/// <param name="Initial">What holds at entry.</param>
/// <param name="Externals">The routines outside the image.</param>
/// <param name="FreeZeroPage">The zero-page cells the image may use.</param>
public sealed record MachineProfile(string Id, string Cpu, ushort? LoadAddress, ImmutableArray<EntryPoint> EntryPoints, ImmutableArray<AddressRange> Regions,
  InitialState Initial, ImmutableArray<ExternalRoutine> Externals, ImmutableArray<ZeroPageSpan> FreeZeroPage) {

  /// <summary>
  /// The RAM regions whose document does not state <c>executable</c>. Their range in <see cref="Regions"/>
  /// says <see langword="false"/>; an image makes them executable when it has bytes in them.
  /// </summary>
  public ImmutableHashSet<string> UnstatedExecutable { get; init; } = [];

  /// <summary>The I/O ports of a CPU with a port address space, such as the Z80; empty for one without, or when the document names none.</summary>
  public ImmutableArray<PortRange> Ports { get; init; } = [];

  /// <summary>The address map of <see cref="Regions"/> over the 16-bit address space.</summary>
  /// <exception cref="MachineException">The regions overlap or leave the address space; a loaded profile never does.</exception>
  public IAddressMap AddressMap => new AddressMap(this.Regions, 16, this.Cpu);

  /// <summary>The number of free zero-page cells.</summary>
  public int FreeZeroPageCells => this.FreeZeroPage.Sum(span => span.Count);

}
