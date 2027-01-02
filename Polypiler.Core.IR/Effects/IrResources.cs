using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>A kind of storage outside the program (ADR 0012 decision 1), which a <see cref="IrPlace"/> of <see cref="IrPlaceKind.Resource"/> names.</summary>
public enum IrResourceKind {

  /// <summary>Standard output.</summary>
  ConsoleOut,

  /// <summary>Standard error.</summary>
  ConsoleErr,

  /// <summary>Standard input: a read consumes what it reads.</summary>
  ConsoleIn,

  /// <summary>Every file and directory, as one.</summary>
  FileSystem,

  /// <summary>The time: two reads give two values.</summary>
  Clock,

  /// <summary>The state of a random source.</summary>
  Random,

  /// <summary>The arguments, the environment variables and the platform: fixed for the run.</summary>
  Environment,

  /// <summary>The process itself, its exit and its exit status: a write of it is a barrier.</summary>
  Process,

  /// <summary>Memory outside the program's own storage, named by its region, or <c>unknown</c>.</summary>
  Memory,

  /// <summary>Registers of a device, named by device and range; every access is volatile.</summary>
  Device,

  /// <summary>The state of the digests a program holds (#2993): what each has hashed since it was made or finished.</summary>
  Digest

}

/// <summary>The resources of ADR 0012: their places in an effect summary, and whether two reads of one give the same value.</summary>
public static class IrResources {

  /// <summary>The identity of the memory a program cannot name, which overlaps every region.</summary>
  public const string UnknownMemory = "unknown";

  /// <summary>The identity of a device a program cannot name, which overlaps every device.</summary>
  public const string AnyDevice = "*";

  /// <summary>The place of a resource in an effect summary.</summary>
  /// <param name="kind">The kind.</param>
  /// <param name="identity">The region or the device of <see cref="IrResourceKind.Memory"/> and <see cref="IrResourceKind.Device"/>; none for the others.</param>
  /// <returns>The place: the kind's name, with the identity after a colon.</returns>
  public static IrPlace Of(IrResourceKind kind, string? identity = null) {
    if ((kind is IrResourceKind.Memory or IrResourceKind.Device) != identity is not null)
      throw new ArgumentException(identity is null ? $"{kind} needs an identity" : $"{kind} has no identity", nameof(identity));

    return new(IrPlaceKind.Resource, identity is null ? kind.ToString() : $"{kind}:{identity}");
  }

  /// <summary>The kind of a resource's place.</summary>
  /// <param name="place">A place of <see cref="IrPlaceKind.Resource"/>.</param>
  /// <returns>Its kind.</returns>
  public static IrResourceKind KindOf(IrPlace place) {
    ArgumentNullException.ThrowIfNull(place);
    if (place.Kind != IrPlaceKind.Resource)
      throw new ArgumentException($"{place} is no resource", nameof(place));

    var colon = place.Name.IndexOf(':', StringComparison.Ordinal);
    return Enum.Parse<IrResourceKind>(colon < 0 ? place.Name : place.Name[..colon]);
  }

  /// <summary>Whether two reads of a resource with no write between them give the same value: such a read may be merged or computed once.</summary>
  /// <param name="kind">The kind.</param>
  /// <returns><see langword="true"/> for the environment and memory; <see langword="false"/> for the others, whose reads never merge.</returns>
  public static bool IsStable(IrResourceKind kind) => kind is IrResourceKind.Environment or IrResourceKind.Memory;

  /// <summary>
  /// The targets an access of a resource orders against (ADR 0012 decision 2): the three console streams
  /// are one, <c>Memory unknown</c> overlaps every region and <c>Device *</c> every device.
  /// </summary>
  internal static bool Overlap(IrPlace left, IrPlace right) {
    if (left == right)
      return true;

    // The place a parameter passed by reference names may be any storage of the program (ADR 0013), but no
    // resource and no state of the machine, which no reference names (ADR 0016 §3).
    if (left.Kind == IrPlaceKind.Referent || right.Kind == IrPlaceKind.Referent)
      return left.Kind is not (IrPlaceKind.Resource or IrPlaceKind.Machine) && right.Kind is not (IrPlaceKind.Resource or IrPlaceKind.Machine);

    if (left.Kind != IrPlaceKind.Resource || right.Kind != IrPlaceKind.Resource)
      return false;

    var (a, b) = (KindOf(left), KindOf(right));
    if (IsConsole(a) && IsConsole(b))
      return true;

    if (a != b)
      return false;

    // Two places of one kind that differ have identities: memory or devices. Unknown memory may be any
    // region, and every device stands behind the device of any name.
    var any = a == IrResourceKind.Memory ? UnknownMemory : AnyDevice;
    return left.Name.EndsWith(":" + any, StringComparison.Ordinal) || right.Name.EndsWith(":" + any, StringComparison.Ordinal);
  }

  /// <summary>Whether any place of one set overlaps one of the other.</summary>
  internal static bool Overlap(IReadOnlySet<IrPlace> left, IReadOnlySet<IrPlace> right) => left.Any(place => right.Any(other => Overlap(place, other)));

  /// <summary>Whether an access of one place orders against an access of the other by ADR 0012's rule; the targets of <see cref="IrEffects.Commutes"/>.</summary>
  /// <param name="left">One place.</param>
  /// <param name="right">The other.</param>
  /// <returns><see langword="true"/> when they may be the same storage.</returns>
  public static bool Overlaps(IrPlace left, IrPlace right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    return Overlap(left, right);
  }

  /// <summary>Whether a place is one of the three console streams, every access of which is an observable event (ADR 0016 §2).</summary>
  /// <param name="place">The place.</param>
  public static bool IsConsole(IrPlace place) => place?.Kind == IrPlaceKind.Resource && IsConsole(KindOf(place));

  /// <summary>Whether a write of a place is an observable event (ADR 0016 §2): a write of the file system, the process or a device.</summary>
  /// <param name="place">The place.</param>
  public static bool IsEventWhenWritten(IrPlace place)
    => place?.Kind == IrPlaceKind.Resource && KindOf(place) is IrResourceKind.FileSystem or IrResourceKind.Process or IrResourceKind.Device;

  private static bool IsConsole(IrResourceKind kind) => kind is IrResourceKind.ConsoleOut or IrResourceKind.ConsoleErr or IrResourceKind.ConsoleIn;

}
