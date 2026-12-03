using System;
using System.Collections.Immutable;
using System.Numerics;

namespace Polypiler.Core.IR.Interpreter;

/// <summary>How a run treats an access an evaluator reports outside its region (<see cref="EvaluationContext.OutOfBounds"/>).</summary>
public enum BoundsMode {

  /// <summary>Each access behaves as its contract says: an access marked in bounds or unchecked is not checked, and the evaluator goes on.</summary>
  Contract,

  /// <summary>Every access is checked against its region, also one its contract marks in bounds or unchecked; one outside aborts the run with <c>PLY0142</c>.</summary>
  CheckAll

}

/// <summary>The order of the bytes of a plain multi-byte load or store.</summary>
public enum ByteOrder {

  /// <summary>The least significant byte first.</summary>
  Little,

  /// <summary>The most significant byte first.</summary>
  Big

}

/// <summary>Maps the addresses of a run's memory to allocations and offsets in them, and back.</summary>
public interface IMemoryModel {

  /// <summary>The address of a byte of an allocation.</summary>
  /// <param name="allocation">The number of the allocation, from 0 in the order the run made them.</param>
  /// <param name="offset">The byte offset in it.</param>
  /// <returns>The address.</returns>
  BigInteger Address(long allocation, long offset);

  /// <summary>The allocation and offset an address names, or <see langword="null"/> when it names none.</summary>
  /// <param name="address">The address.</param>
  /// <returns>The allocation and offset, or <see langword="null"/>.</returns>
  (long Allocation, long Offset)? Locate(BigInteger address);

}

/// <summary>
/// The flat memory model, the default: one address space in which allocation <c>a</c> starts at
/// <c>(a + 1) · 2^32</c>, so that no allocation starts at the null address and each has 4 GiB before the next.
/// The segmented model is the one of #369.
/// </summary>
public sealed class FlatMemoryModel : IMemoryModel {

  private const int Shift = 32;

  /// <summary>The one instance.</summary>
  public static FlatMemoryModel Instance { get; } = new();

  private FlatMemoryModel() { }

  /// <inheritdoc />
  /// <exception cref="ArgumentOutOfRangeException">The allocation or the offset is negative, or the offset is 4 GiB or more.</exception>
  public BigInteger Address(long allocation, long offset) {
    ArgumentOutOfRangeException.ThrowIfNegative(allocation);
    ArgumentOutOfRangeException.ThrowIfNegative(offset);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, 1L << Shift);
    return ((BigInteger)allocation + 1 << Shift) + offset;
  }

  /// <inheritdoc />
  public (long Allocation, long Offset)? Locate(BigInteger address) {
    var allocation = (address >> Shift) - 1;
    return address.Sign < 0 || allocation.Sign < 0 || allocation > long.MaxValue
      ? null
      : ((long)allocation, (long)(address & ((BigInteger.One << Shift) - 1)));
  }

}

/// <summary>
/// The order in which a parallel execution node runs its iterations, and how it cuts them into chunks: a
/// test chooses it, so that a result that depends on the order shows.
/// </summary>
public interface ISchedule {

  /// <summary>The iterations in the order they run.</summary>
  /// <param name="count">The number of iterations, 0 or more.</param>
  /// <returns>A permutation of <c>0</c> to <c>count - 1</c>.</returns>
  ImmutableArray<long> Order(long count);

  /// <summary>The chunks the iterations are cut into: consecutive ranges that cover <c>0</c> to <c>count - 1</c> once.</summary>
  /// <param name="count">The number of iterations, 0 or more.</param>
  /// <returns>The chunks, in order of their starts; none for no iterations.</returns>
  ImmutableArray<(long Start, long Length)> Chunks(long count);

}

/// <summary>The built-in schedules.</summary>
public static class Schedules {

  /// <summary>The iterations in ascending order, in one chunk.</summary>
  public static ISchedule Ascending { get; } = new Ordered(false);

  /// <summary>The iterations in descending order, in one chunk.</summary>
  public static ISchedule Descending { get; } = new Ordered(true);

  /// <summary>A permutation and chunks that a seed fixes: the same seed gives the same schedule on every host.</summary>
  /// <param name="seed">The seed.</param>
  /// <returns>The schedule.</returns>
  public static ISchedule Seeded(ulong seed) => new Shuffled(seed);

  private static void Check(long count) => ArgumentOutOfRangeException.ThrowIfNegative(count);

  private static ImmutableArray<(long Start, long Length)> Whole(long count) => count == 0 ? [] : [(0, count)];

  private sealed class Ordered(bool descending) : ISchedule {

    public ImmutableArray<long> Order(long count) {
      Check(count);
      var order = ImmutableArray.CreateBuilder<long>((int)count);
      for (var index = 0L; index < count; ++index)
        order.Add(descending ? count - 1 - index : index);

      return order.MoveToImmutable();
    }

    public ImmutableArray<(long Start, long Length)> Chunks(long count) {
      Check(count);
      return Whole(count);
    }

  }

  /// <summary>
  /// A seeded schedule. Its numbers come from SplitMix64 (Steele, Lea and Flood, "Fast splittable
  /// pseudorandom number generators", OOPSLA 2014), written out here so that no host's
  /// <see cref="Random"/> decides them.
  /// </summary>
  private sealed class Shuffled(ulong seed) : ISchedule {

    public ImmutableArray<long> Order(long count) {
      Check(count);
      var order = new long[count];
      for (var index = 0L; index < count; ++index)
        order[index] = index;

      // Fisher-Yates, from the end.
      var state = seed;
      for (var index = count - 1; index > 0; --index) {
        var other = (long)(Next(ref state) % (ulong)(index + 1));
        (order[index], order[other]) = (order[other], order[index]);
      }

      return [.. order];
    }

    public ImmutableArray<(long Start, long Length)> Chunks(long count) {
      Check(count);
      var chunks = ImmutableArray.CreateBuilder<(long Start, long Length)>();
      var state = ~seed;
      for (var start = 0L; start < count;) {
        var length = Math.Min(count - start, (long)(Next(ref state) % 8) + 1);
        chunks.Add((start, length));
        start += length;
      }

      return chunks.ToImmutable();
    }

    private static ulong Next(ref ulong state) {
      var z = state += 0x9E3779B97F4A7C15UL;
      z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
      z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
      return z ^ (z >> 31);
    }

  }

}

/// <summary>
/// How <see cref="IrInterpreter.Run"/> runs a function (#119). A run is deterministic: no option and no part
/// of the result depends on the host, the clock, the culture or the order of a dictionary.
/// </summary>
/// <param name="MaxSteps">The most steps the run may take: each statement executed is one, and so is each call and each pass of a loop.</param>
/// <param name="MaxCallDepth">The most frames the run may nest, the called function's own counted.</param>
/// <param name="Externals">What the foreign functions the run calls do; without one, the first such call aborts with <c>PLY0123</c>.</param>
/// <param name="Bounds">How an access an evaluator reports outside its region is treated.</param>
/// <param name="ByteOrder">The byte order of plain multi-byte loads and stores.</param>
/// <param name="Memory">The memory model; <see langword="null"/> for <see cref="FlatMemoryModel"/>.</param>
/// <param name="Schedule">The order of the iterations of parallel execution nodes; <see langword="null"/> for <see cref="Schedules.Ascending"/>.</param>
/// <param name="RecordValues">Whether the result records every value each variable is given.</param>
/// <param name="Evaluators">Evaluators that replace the interpreter's own meaning of operations; <see langword="null"/> for none.</param>
public sealed record InterpreterOptions(
  long MaxSteps = InterpreterOptions.DefaultMaxSteps,
  int MaxCallDepth = InterpreterOptions.DefaultMaxCallDepth,
  IExternalModel? Externals = null,
  BoundsMode Bounds = BoundsMode.Contract,
  ByteOrder ByteOrder = ByteOrder.Little,
  IMemoryModel? Memory = null,
  ISchedule? Schedule = null,
  bool RecordValues = false,
  OpcodeEvaluatorRegistry? Evaluators = null) {

  /// <summary>The default of <see cref="MaxSteps"/>.</summary>
  public const long DefaultMaxSteps = 10_000_000;

  /// <summary>The default of <see cref="MaxCallDepth"/>.</summary>
  public const int DefaultMaxCallDepth = 10_000;

  /// <summary>The options of a run that names none.</summary>
  public static InterpreterOptions Default { get; } = new();

  /// <summary>The memory model in effect.</summary>
  public IMemoryModel MemoryModel => this.Memory ?? FlatMemoryModel.Instance;

  /// <summary>The schedule in effect.</summary>
  public ISchedule ScheduleInEffect => this.Schedule ?? Schedules.Ascending;

}
