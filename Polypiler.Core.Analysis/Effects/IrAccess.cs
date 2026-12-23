using System;
using System.Runtime.CompilerServices;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Effects;

/// <summary>How an access touches its target (ADR 0012).</summary>
public enum IrAccessMode {

  /// <summary>It reads the target.</summary>
  Read,

  /// <summary>It writes the target.</summary>
  Write,

  /// <summary>It reads and writes the target: a volatile access, a console read, a call that does both.</summary>
  ReadWrite

}

/// <summary>The ways an access may trap (ADR 0016 §1).</summary>
[Flags]
public enum FaultKind {

  /// <summary>An index or an offset outside its region.</summary>
  Bounds = 1,

  /// <summary>An access through a null array, object or pointer.</summary>
  Null = 2,

  /// <summary>A misaligned access where the profile traps on one.</summary>
  Alignment = 4,

  /// <summary>A device that refuses the access.</summary>
  Device = 8,

  /// <summary>Every kind: what an access of an operation the analysis cannot see into may raise.</summary>
  All = Bounds | Null | Alignment | Device

}

/// <summary>The atomic ordering of an access (ADR 0016 §1); <see cref="None"/> for a plain one.</summary>
public enum IrAccessOrdering {

  /// <summary>A plain access.</summary>
  None,

  /// <summary>Atomic, with no order beyond its own.</summary>
  Relaxed,

  /// <summary>Atomic: nothing after it moves above it.</summary>
  Acquire,

  /// <summary>Atomic: nothing before it moves below it.</summary>
  Release,

  /// <summary>Both <see cref="Acquire"/> and <see cref="Release"/>.</summary>
  AcquireRelease,

  /// <summary>One total order with every other sequentially consistent access.</summary>
  SequentiallyConsistent

}

/// <summary>Why a later operation depends on an earlier one (ADR 0016 §2).</summary>
public enum DependenceKind {

  /// <summary>Flow: the earlier writes what the later reads.</summary>
  ReadAfterWrite,

  /// <summary>Anti: the earlier reads what the later writes.</summary>
  WriteAfterRead,

  /// <summary>Output: both write the same storage.</summary>
  WriteAfterWrite,

  /// <summary>Both are observable events, or one is the exit barrier or an ordering atomic: the order of the trace.</summary>
  Order,

  /// <summary>The later may fault, and the earlier may fault too or writes what is observable after a trap: the order of faults.</summary>
  Control

}

/// <summary>
/// The allocation within a target an access touches (ADR 0016 §1): an allocation site the function makes, or
/// <see cref="Unknown"/> - any allocation its target may stand for.
/// </summary>
public sealed class IrAccessRegion : IEquatable<IrAccessRegion> {

  private IrAccessRegion(string name, object? allocation, long? length) {
    this.Name = name;
    this.Allocation = allocation;
    this.Length = length;
  }

  /// <summary>Any allocation of the target.</summary>
  public static IrAccessRegion Unknown { get; } = new("unknown", null, null);

  /// <summary>The storage one allocation makes, by the node that makes it: two regions of distinct nodes never share a unit.</summary>
  /// <param name="name">How remarks name it: the variable that holds it, or the site.</param>
  /// <param name="allocation">The node that makes it, compared by identity.</param>
  /// <param name="length">The number of units it holds, where known.</param>
  /// <returns>The region.</returns>
  public static IrAccessRegion Of(string name, object allocation, long? length = null) {
    ArgumentException.ThrowIfNullOrEmpty(name);
    ArgumentNullException.ThrowIfNull(allocation);
    return new(name, allocation, length);
  }

  /// <summary>The storage a variable holds when the analysis does not know which allocation that is: compared as <see cref="Unknown"/>, named after the variable.</summary>
  /// <param name="name">The variable.</param>
  /// <returns>The region.</returns>
  public static IrAccessRegion Held(string name) {
    ArgumentException.ThrowIfNullOrEmpty(name);
    return new(name, null, null);
  }

  /// <summary>How remarks name the region.</summary>
  public string Name { get; }

  /// <summary>The node that makes the allocation; <see langword="null"/> when it may be any.</summary>
  public object? Allocation { get; }

  /// <summary>The number of units of the allocation, where known.</summary>
  public long? Length { get; }

  /// <summary>Whether the region may be any allocation of its target.</summary>
  public bool IsUnknown => this.Allocation is null;

  /// <summary>Whether two regions are proven to be distinct allocations: both known, made by different nodes.</summary>
  /// <param name="other">The other region.</param>
  public bool IsDistinctFrom(IrAccessRegion other) {
    ArgumentNullException.ThrowIfNull(other);
    return this.Allocation is not null && other.Allocation is not null && !ReferenceEquals(this.Allocation, other.Allocation);
  }

  /// <inheritdoc/>
  public bool Equals(IrAccessRegion? other) => other is not null && this.Name == other.Name && ReferenceEquals(this.Allocation, other.Allocation) && this.Length == other.Length;

  /// <inheritdoc/>
  public override bool Equals(object? obj) => this.Equals(obj as IrAccessRegion);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Name, this.Allocation is null ? 0 : RuntimeHelpers.GetHashCode(this.Allocation), this.Length);

  /// <summary>The name.</summary>
  public override string ToString() => this.Name;

}

/// <summary>
/// One operation touching one target (ADR 0016 §1): the target, how and whether volatile, the allocation, the first
/// unit as a range, the number of units from each, the alignment, the ways it may trap and its atomic ordering.
/// </summary>
/// <param name="Target">The place or resource of ADR 0012, or a <see cref="IrPlaceKind.Machine"/> place.</param>
/// <param name="Mode">How it touches the target.</param>
/// <param name="Volatile">Whether it is a volatile access.</param>
/// <param name="Region">The allocation within the target.</param>
/// <param name="Offset">The first unit touched, relative to the region: elements of an array or a field, bytes otherwise.</param>
/// <param name="Size">The number of units touched from each offset.</param>
/// <param name="Alignment">The largest power of two dividing every byte address it may start at.</param>
/// <param name="Fault">The ways it may trap; <see langword="null"/> when it cannot.</param>
/// <param name="Ordering">Its atomic ordering.</param>
public sealed record IrAccess(IrPlace Target, IrAccessMode Mode, bool Volatile, IrAccessRegion Region, ValueRange Offset, long Size, int Alignment, FaultKind? Fault,
  IrAccessOrdering Ordering = IrAccessOrdering.None) {

  /// <summary>The target of an access that may touch anything: a call or an operation the analysis cannot see into.</summary>
  public static IrPlace Everything { get; } = new(IrPlaceKind.Resource, "*");

  /// <summary>An access of a whole target: any allocation, any offset, one unit, alignment 1.</summary>
  /// <param name="target">The target.</param>
  /// <param name="mode">How it touches it.</param>
  /// <param name="fault">The ways it may trap.</param>
  /// <param name="isVolatile">Whether it is volatile.</param>
  /// <returns>The access.</returns>
  public static IrAccess Whole(IrPlace target, IrAccessMode mode, FaultKind? fault = null, bool isVolatile = false)
    => new(target, mode, isVolatile, IrAccessRegion.Unknown, ValueRange.Unknown, 1, 1, fault);

  /// <summary>Whether it reads its target.</summary>
  public bool Reads => this.Mode is IrAccessMode.Read or IrAccessMode.ReadWrite;

  /// <summary>Whether it writes its target.</summary>
  public bool Writes => this.Mode is IrAccessMode.Write or IrAccessMode.ReadWrite;

  /// <summary>
  /// Whether it is an observable event (ADR 0016 §2): a volatile access, an access of a console stream, a write of
  /// the file system, the process or a device, or a write that may touch anything.
  /// </summary>
  public bool IsObservableEvent
    => this.Volatile || (this.Target == Everything ? this.Writes : IrResources.IsConsole(this.Target) || (this.Writes && IrResources.IsEventWhenWritten(this.Target)));

  /// <summary>Whether a trap leaves what it writes for a handler or the outside world to see: anything but a variable of the function.</summary>
  public bool WritesWhatOutlivesATrap => this.Writes && this.Target.Kind != IrPlaceKind.Local;

  /// <summary>
  /// Whether two accesses may touch the same unit (ADR 0016 §1): their targets overlap by ADR 0012's rule, their
  /// regions may be one allocation and the units they cover meet. Two accesses whose covers are disjoint never
  /// overlap, whatever their regions: in one allocation they touch other units, in two they touch other storage.
  /// </summary>
  /// <param name="other">The other access.</param>
  public bool Overlaps(IrAccess other) {
    ArgumentNullException.ThrowIfNull(other);
    if (this.Target == Everything || other.Target == Everything)
      return true;

    if (!IrResources.Overlaps(this.Target, other.Target) || this.Region.IsDistinctFrom(other.Region))
      return false;

    // Units of different places (an element and a field, two resources) are not comparable: only the targets decide.
    return this.Target != other.Target || Meet(this.Cover, other.Cover);
  }

  /// <summary>The units it covers: <c>[Offset.Min, Offset.Max + Size - 1]</c>; unknown when the offset is.</summary>
  public ValueRange Cover => this.Offset.IsUnknown || this.Offset.IsEmpty ? this.Offset : new(this.Offset.Min, this.Offset.Max + Math.Max(this.Size, 1) - 1);

  /// <summary>
  /// The dependence of this access, run later, on an earlier one (ADR 0016 §2), or <see langword="null"/> when the two may
  /// swap. <see cref="DependenceKind.Order"/> comes first, as no range lifts it; then the data dependences of storage
  /// the two may share - flow before output before anti; then the order of faults.
  /// </summary>
  /// <param name="earlier">The access that runs first.</param>
  /// <returns>The kind, or <see langword="null"/>.</returns>
  public DependenceKind? Conflicts(IrAccess earlier) {
    ArgumentNullException.ThrowIfNull(earlier);
    if (Ordered(earlier, this))
      return DependenceKind.Order;

    if (this.Overlaps(earlier)) {
      if (earlier.Writes && this.Reads)
        return DependenceKind.ReadAfterWrite;
      if (earlier.Writes && this.Writes)
        return DependenceKind.WriteAfterWrite;
      if (earlier.Reads && this.Writes)
        return DependenceKind.WriteAfterRead;
    }

    return this.Fault is not null && (earlier.Fault is not null || earlier.WritesWhatOutlivesATrap) ? DependenceKind.Control : null;
  }

  /// <summary>The orders of ADR 0016 §2 that no storage expresses: two observable events, the exit barrier, an ordering atomic.</summary>
  private static bool Ordered(IrAccess first, IrAccess second)
    => (first.IsObservableEvent && second.IsObservableEvent) || Bars(first, second) || Bars(second, first) || Publishes(first, second) || Publishes(second, first);

  /// <summary>A write of the process - its exit - and any access of a resource.</summary>
  private static bool Bars(IrAccess exit, IrAccess other)
    => exit.Writes && exit.Target == IrResources.Of(IrResourceKind.Process) && other.Target.Kind == IrPlaceKind.Resource;

  /// <summary>An atomic access that orders more than itself, and an access of storage it may publish: any but a variable of the function or a resource.</summary>
  private static bool Publishes(IrAccess atomic, IrAccess other)
    => atomic.Ordering is IrAccessOrdering.Acquire or IrAccessOrdering.Release or IrAccessOrdering.AcquireRelease or IrAccessOrdering.SequentiallyConsistent
      && other.Target.Kind is not (IrPlaceKind.Local or IrPlaceKind.Resource);

  private static bool Meet(ValueRange left, ValueRange right)
    => left.IsUnknown || right.IsUnknown || (!left.IsEmpty && !right.IsEmpty && left.Min <= right.Max && right.Min <= left.Max);

  /// <summary>The access in words, as remarks show it: mode, target, region and the units it covers.</summary>
  public override string ToString()
    => $"{this.Mode.ToString().ToLowerInvariant()}{(this.Volatile ? " volatile" : "")} {this.Target} {this.Region} {(this.Cover.IsUnknown ? "whole" : $"[{this.Cover.Min}, {this.Cover.Max}]")}"
      + (this.Fault is { } fault ? $" may fault: {fault.ToString().ToLowerInvariant()}" : "");

}
