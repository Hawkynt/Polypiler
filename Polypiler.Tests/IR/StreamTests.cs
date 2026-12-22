using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// Streams (#378, <c>docs/reference/streams.md</c>): the type <c>stream&lt;T, caps&gt;</c>, its operations in the
/// interpreter over memory and over a chunked model, the verifier's rules PLY0170 and PLY0171, the capability ×
/// operation matrix, the module format and every backend refusing streams. <c>System.IO.MemoryStream</c> and a
/// wrapper that reads at most k bytes at a time are the oracle, run in the test itself. Each test names the row of
/// the issue's test design it covers.
/// </summary>
[TestFixture]
public sealed class StreamTests {

  private static readonly IrLocal _data = new("data", IrType.Array(IrType.U8));
  private static readonly IrLocal _target = new("dst", IrType.Array(IrType.U8));
  private static readonly IrLocal _log = new("log", IrType.Array(IrType.I64));

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrConst Int(long value) => new(IrType.I32, value);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrType Stream(IrStreamCapabilities capabilities, IrType? element = null) => IrType.Stream(element ?? IrType.U8, capabilities);

  private const IrStreamCapabilities R = IrStreamCapabilities.Read;
  private const IrStreamCapabilities W = IrStreamCapabilities.Write;
  private const IrStreamCapabilities S = IrStreamCapabilities.Seek;
  private const IrStreamCapabilities L = IrStreamCapabilities.Length;

  /// <summary>A view of an array: all of it, or <paramref name="count"/> elements from <paramref name="start"/>.</summary>
  private static IrIntrinsic View(IrLocal array, int start = -1, int count = 0, bool readOnly = false) {
    var type = readOnly ? IrType.ReadOnlySpan(array.Type.Element!) : IrType.Span(array.Type.Element!);
    return start < 0 ? Op(IrIntrinsicOp.ViewOf, type, Ref(array)) : Op(IrIntrinsicOp.ViewOf, type, Ref(array), Int(start), Int(count));
  }

  /// <summary>A stream local over the whole of <c>data</c>, read-only or writable.</summary>
  private static (IrLocal Stream, IrStmt Declare) Over(IrStreamCapabilities capabilities, bool readOnly) {
    var stream = new IrLocal("s", Stream(capabilities));
    return (stream, new IrDeclare(stream, Op(IrIntrinsicOp.StreamOver, stream.Type, View(_data, readOnly: readOnly))));
  }

  /// <summary>A value stored at an index of <c>log</c>, as an i64.</summary>
  private static IrStmt Logged(int index, IrExpr value)
    => new IrStore(Ref(_log), Int(index), value.Type == IrType.I64 ? value : new IrConvert(IrType.I64, value, IrConversion.Wrap));

  /// <summary>A function F(data, dst, log) that runs the statements.</summary>
  private static IrModule Program(IReadOnlyList<IrLocal> locals, params IrStmt[] body)
    => new("Streams", [new IrFunction("F", true, IrType.Void, [_data, _target, _log], locals, new IrBlock(body))]);

  /// <summary>A function F(s) over a stream the host gives.</summary>
  private static IrModule Given(IrLocal stream, IrType returns, IReadOnlyList<IrLocal> locals, params IrStmt[] body)
    => new("Streams", [new IrFunction("F", true, returns, [stream], locals, new IrBlock(body))]);

  private static void Verified(IrModule module) => Assert.That(IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message), Is.Empty);

  /// <summary>Runs F over data, a destination and a log of the given sizes; the trap, if any, and the three arrays after it.</summary>
  private static (IrTrap? Trap, byte[] Data, byte[] Target, long[] Log) Run(IrModule module, byte[] data, int target, int log) {
    Verified(module);
    var (targetArray, logArray) = (new byte[target], Enumerable.Repeat(-1L, log).ToArray());
    try {
      IrInterpreter.Call(module, "F", [data, targetArray, logArray]);
      return (null, data, targetArray, logArray);
    } catch (IrTrapException trap) {
      return (trap.Trap, data, targetArray, logArray);
    }
  }

  private static byte[] Bytes(params int[] values) => [.. values.Select(value => (byte)value)];

  // ---------------------------------------------------------------- reads (rows 1, 4, 5)

  /// <summary>Row 1: five bytes read two at a time give 2, 2, 1, 0, each read starting where the last ended, and the position ends at 5.</summary>
  [Test]
  public void ReadsAdvanceThePosition_AndEndWithZero() {
    var (stream, declare) = Over(R | S | L, readOnly: true);
    var steps = new List<IrStmt> { declare };
    for (var read = 0; read < 4; ++read)
      steps.Add(Logged(read, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target, 2 * read, 2))));

    steps.Add(Logged(4, Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream))));
    steps.Add(Logged(5, Op(IrIntrinsicOp.StreamLen, IrType.U64, Ref(stream))));
    var (trap, _, target, log) = Run(Program([stream], [.. steps]), Bytes(10, 20, 30, 40, 50), 8, 6);
    Assert.That(trap, Is.Null);
    Assert.That(log, Is.EqualTo(new long[] { 2, 2, 1, 0, 5, 5 }));
    Assert.That(target, Is.EqualTo(Bytes(10, 20, 30, 40, 50, 0, 0, 0)));
  }

  /// <summary>Row 4: over 8 bytes, a chunked stream reads as many at a time as the wrapper of the oracle does, for chunks 1, 3, 8 and 9.</summary>
  [TestCase(1)]
  [TestCase(3)]
  [TestCase(8)]
  [TestCase(9)]
  public void AChunkedStream_ReadsAsTheOracleWrapper(int chunk) {
    var bytes = Bytes(1, 2, 3, 4, 5, 6, 7, 8);
    var expected = new List<long>();
    using (var oracle = new ChunkedStream(new MemoryStream(bytes, false), chunk)) {
      var buffer = new byte[8];
      int count;
      do
        expected.Add(count = oracle.Read(buffer, 0, buffer.Length));
      while (count > 0);
    }

    var stream = new IrLocal("s", Stream(R));
    var reads = Enumerable.Range(0, expected.Count).Select(index => Logged(index, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target)))).ToArray();
    var module = new IrModule("Streams", [new IrFunction("F", true, IrType.Void, [stream, _target, _log], [], new IrBlock(reads))]);
    Verified(module);
    var log = new long[expected.Count];
    IrInterpreter.Call(module, "F", [new ChunkedStreamModel(new MemoryStreamModel(bytes, IrType.U8, false), chunk), new byte[8], log]);
    Assert.That(log, Is.EqualTo(expected));
  }

  /// <summary>Row 5: an empty stream reads 0; an empty destination reads 0 and consumes nothing.</summary>
  [Test]
  public void AnEmptyStreamOrDestination_ReadsZero() {
    var (stream, declare) = Over(R | S, readOnly: true);
    var module = Program([stream], declare,
      Logged(0, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target, 0, 0))),
      Logged(1, Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream))),
      Logged(2, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target))));
    Assert.That(Run(module, Bytes(7, 8), 4, 3).Log, Is.EqualTo(new long[] { 0, 0, 2 }));
    Assert.That(Run(module, [], 4, 3).Log, Is.EqualTo(new long[] { 0, 0, 0 }));
  }

  /// <summary>Row 11 and the semantics of ReadExact: it loops over short reads to fill the view, and traps at a premature end having consumed what there was.</summary>
  [Test]
  public void ReadExact_FillsOverShortReads_AndTrapsAtAPrematureEnd() {
    var stream = new IrLocal("s", Stream(R));
    var module = new IrModule("Streams", [new IrFunction("F", true, IrType.Void, [stream, _target], [], new IrBlock([
      new IrExprStmt(Op(IrIntrinsicOp.StreamReadExact, IrType.Void, Ref(stream), View(_target)))
    ]))]);
    Verified(module);
    var full = new byte[8];
    var model = new MemoryStreamModel(Bytes(1, 2, 3, 4, 5, 6, 7, 8), IrType.U8, false);
    IrInterpreter.Call(module, "F", [new ChunkedStreamModel(model, 3), full]);
    Assert.That((full, model.Position), Is.EqualTo((Bytes(1, 2, 3, 4, 5, 6, 7, 8), 8L)));

    var partial = new byte[4];
    var short3 = new MemoryStreamModel(Bytes(9, 8, 7), IrType.U8, false);
    Assert.That(Assert.Throws<IrTrapException>(() => IrInterpreter.Call(module, "F", [new ChunkedStreamModel(short3, 2), partial]))!.Trap, Is.EqualTo(IrTrap.InvalidOperation));
    Assert.That((partial, short3.Position), Is.EqualTo((Bytes(9, 8, 7, 0), 3L)));

    var none = new byte[0];
    IrInterpreter.Call(module, "F", [new MemoryStreamModel(Array.Empty<byte>(), IrType.U8, false), none]);
  }

  // ---------------------------------------------------------------- seek and write (rows 3, 6, 7)

  /// <summary>Row 6: seeking a read-only stream to 0 and to its length is legal, the next read at the length gives 0; past it, or below 0, traps.</summary>
  [TestCase(0, null, 5L)]
  [TestCase(5, null, 0L)]
  [TestCase(6, IrTrap.ArgumentOutOfRange, -1L)]
  [TestCase(-1, IrTrap.ArgumentOutOfRange, -1L)]
  public void SeekingAReadOnlyStream(long position, IrTrap? trap, long read) {
    var (stream, declare) = Over(R | S, readOnly: true);
    var module = Program([stream], declare,
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, position))),
      Logged(0, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target))));
    var result = Run(module, Bytes(1, 2, 3, 4, 5), 8, 1);
    Assert.That((result.Trap, result.Log[0]), Is.EqualTo((trap, read)));
  }

  /// <summary>Seeking repositions: StreamSeek 3 and a read of 2 give 40, 50 (the scenario of the issue).</summary>
  [Test]
  public void SeekingRepositions() {
    var (stream, declare) = Over(R | S | L, readOnly: true);
    var module = Program([stream], declare,
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, 3))),
      Logged(0, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target, 0, 2))));
    Assert.That(Run(module, Bytes(10, 20, 30, 40, 50), 2, 1).Target, Is.EqualTo(Bytes(40, 50)));
  }

  /// <summary>Row 7: on a fixed 8-byte backing, a write that ends at the end and one in the middle overwrite; one past the end traps having written nothing.</summary>
  [TestCase(5, 3, null, new[] { 0, 0, 0, 0, 0, 7, 7, 7 })]
  [TestCase(2, 3, null, new[] { 0, 0, 7, 7, 7, 0, 0, 0 })]
  [TestCase(6, 3, IrTrap.IndexOutOfRange, new[] { 0, 0, 0, 0, 0, 0, 0, 0 })]
  [TestCase(9, 0, IrTrap.IndexOutOfRange, new[] { 0, 0, 0, 0, 0, 0, 0, 0 })]
  public void WritingAFixedBacking(long at, int count, IrTrap? trap, int[] after) {
    var (stream, declare) = Over(IrStreamCapabilities.All, readOnly: false);
    var module = Program([stream], declare,
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, at))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamWrite, IrType.Void, Ref(stream), View(_target, 0, count, readOnly: true))),
      Logged(0, Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream))));
    var data = new byte[8];
    var program = module.Functions[0];
    var filled = program with { Body = new IrBlock([new IrExprStmt(Op(IrIntrinsicOp.ViewFill, IrType.Void, View(_target), new IrConst(IrType.U8, 7))), .. program.Body.Statements]) };
    var result = Run(module with { Functions = [filled] }, data, 8, 1);
    Assert.That((result.Trap, result.Data), Is.EqualTo((trap, Bytes(after))));
    if (trap is null)
      Assert.That(result.Log[0], Is.EqualTo(at + count));
  }

  /// <summary>A write over a view changes the view's elements, which a stream over the same array reads back; a writable stream may be positioned past its end, where a read gives 0.</summary>
  [Test]
  public void AWrite_ChangesTheElementsOfTheView() {
    var (stream, declare) = Over(IrStreamCapabilities.All, readOnly: false);
    var module = Program([stream], declare,
      new IrExprStmt(Op(IrIntrinsicOp.StreamWrite, IrType.Void, Ref(stream), View(_target, 0, 2))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamFlush, IrType.Void, Ref(stream))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, 1))),
      Logged(0, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target, 2, 2))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, 10))),
      Logged(1, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target, 2, 2))),
      Logged(2, Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream))));
    var program = module.Functions[0];
    var seeded = program with { Body = new IrBlock([new IrStore(Ref(_target), Int(0), new IrConst(IrType.U8, 5)), new IrStore(Ref(_target), Int(1), new IrConst(IrType.U8, 6)), .. program.Body.Statements]) };
    var result = Run(module with { Functions = [seeded] }, Bytes(1, 2, 3), 4, 3);
    Assert.That(result.Trap, Is.Null);
    Assert.That((result.Data, result.Target, result.Log), Is.EqualTo((Bytes(5, 6, 3), Bytes(5, 6, 6, 3), new long[] { 2, 0, 10 })));
  }

  /// <summary>
  /// Row 3: random programs of reads, writes, seeks, positions, lengths and flushes on a memory stream give what
  /// <c>MemoryStream</c> gives - counts, positions, lengths, the bytes read and the backing after - and trap where
  /// it throws: <c>NotSupportedException</c> for a write past the fixed backing is the trap IndexOutOfRange.
  /// </summary>
  [TestCase(false, 378)]
  [TestCase(true, 378)]
  [TestCase(false, 1)]
  [TestCase(true, 2)]
  [TestCase(true, 3)]
  public void RandomPrograms_MatchMemoryStream(bool writable, int seed) {
    var random = new Random(seed);
    for (var program = 0; program < 40; ++program) {
      var length = random.Next(0, 12);
      var data = Enumerable.Range(0, length).Select(_ => (byte)random.Next(256)).ToArray();
      var steps = Enumerable.Range(0, 12).Select(_ => Step(random, writable, length)).ToList();
      var (expected, expectedData, expectedTarget) = Oracle(data, writable, steps);
      var (stream, declare) = Over(writable ? IrStreamCapabilities.All : R | S | L, readOnly: !writable);
      var module = Program([stream], [declare, .. steps.Select((step, index) => Statement(step, index, stream))]);
      var (trap, actualData, actualTarget, log) = Run(module, (byte[])data.Clone(), 64, steps.Count);
      var actual = log.Take(expected.Count(outcome => outcome is not string)).Select(value => (object)value).ToList();
      if (trap is { } trapped)
        actual.Add(trapped.ToString());

      Assert.That(actual, Is.EqualTo(expected), $"program {program}: {string.Join(", ", steps)}");
      Assert.That((actualData, actualTarget), Is.EqualTo((expectedData, expectedTarget)), $"program {program}");
    }
  }

  /// <summary>One step of a random program: what it does and its argument; reads go to their own run of the destination.</summary>
  private sealed record ProgramStep(string Kind, int Argument, int At);

  private static ProgramStep Step(Random random, bool writable, int length) {
    var kind = random.Next(writable ? 6 : 5) switch { 0 or 1 => "read", 2 => "seek", 3 => "pos", 4 => writable ? "flush" : "len", _ => "write" };
    if (kind == "read") {
      // Each read goes to bytes of its own below 60, where the writes take theirs from.
      return new(kind, random.Next(0, 4), random.Next(0, 57));
    }

    return kind switch {
      "seek" => new(kind, random.Next(0, length + (writable ? 4 : 1)), 0),
      "write" => new(kind, random.Next(0, 4), random.Next(0, 4)),
      _ => new(kind, 0, 0)
    };
  }

  private static IrStmt Statement(ProgramStep step, int index, IrLocal stream) => step.Kind switch {
    "read" => Logged(index, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(_target, step.At, step.Argument))),
    "seek" => new IrBlock([new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, step.Argument))), Logged(index, new IrConst(IrType.I64, 0))]),
    "pos" => Logged(index, Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream))),
    "len" => Logged(index, Op(IrIntrinsicOp.StreamLen, IrType.U64, Ref(stream))),
    "flush" => new IrBlock([new IrExprStmt(Op(IrIntrinsicOp.StreamFlush, IrType.Void, Ref(stream))), Logged(index, new IrConst(IrType.I64, 0))]),
    // A write of the bytes 60.. of the destination, which the program fills with a pattern first.
    _ => new IrBlock([
      new IrExprStmt(Op(IrIntrinsicOp.ViewFill, IrType.Void, View(_target, 60, 4), new IrConst(IrType.U8, 0xA0 + step.At))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamWrite, IrType.Void, Ref(stream), View(_target, 60, step.Argument, readOnly: true))),
      Logged(index, new IrConst(IrType.I64, 0))
    ])
  };

  /// <summary>The outcome of each step on a <c>MemoryStream</c> until the first exception, named as the trap the IR gives for it, and the arrays after.</summary>
  private static (List<object> Outcomes, byte[] Data, byte[] Target) Oracle(byte[] data, bool writable, IReadOnlyList<ProgramStep> steps) {
    var (backing, target, outcomes) = ((byte[])data.Clone(), new byte[64], new List<object>());
    using var stream = new MemoryStream(backing, writable);
    foreach (var step in steps) {
      try {
        switch (step.Kind) {
          case "read":
            outcomes.Add((long)stream.Read(target, step.At, step.Argument));
            break;
          case "seek":
            stream.Seek(step.Argument, SeekOrigin.Begin);
            outcomes.Add(0L);
            break;
          case "pos":
            outcomes.Add(stream.Position);
            break;
          case "len":
            outcomes.Add(stream.Length);
            break;
          case "flush":
            stream.Flush();
            outcomes.Add(0L);
            break;
          default:
            Array.Fill(target, (byte)(0xA0 + step.At), 60, 4);
            stream.Write(target, 60, step.Argument);
            outcomes.Add(0L);
            break;
        }
      } catch (NotSupportedException) {
        outcomes.Add(nameof(IrTrap.IndexOutOfRange));
        break;
      }
    }

    return (outcomes, backing, target);
  }

  /// <summary>The wrapper of the oracle for short reads: a stream that reads at most <paramref name="chunk"/> bytes at a time from another.</summary>
  private sealed class ChunkedStream(Stream inner, int chunk) : Stream {
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(count, chunk));
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => inner.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

    protected override void Dispose(bool disposing) {
      if (disposing)
        inner.Dispose();

      base.Dispose(disposing);
    }
  }

  // ---------------------------------------------------------------- close (row 10)

  /// <summary>Row 10: every operation after StreamClose traps with InvalidOperation; closing again does not.</summary>
  [TestCase(IrIntrinsicOp.StreamRead)]
  [TestCase(IrIntrinsicOp.StreamWrite)]
  [TestCase(IrIntrinsicOp.StreamSeek)]
  [TestCase(IrIntrinsicOp.StreamPos)]
  [TestCase(IrIntrinsicOp.StreamLen)]
  [TestCase(IrIntrinsicOp.StreamFlush)]
  [TestCase(IrIntrinsicOp.StreamClose)]
  public void UseAfterClose_Traps(IrIntrinsicOp op) {
    var (stream, declare) = Over(IrStreamCapabilities.All, readOnly: false);
    IrExpr after = op switch {
      IrIntrinsicOp.StreamRead => Op(op, IrType.I64, Ref(stream), View(_target)),
      IrIntrinsicOp.StreamWrite => Op(op, IrType.Void, Ref(stream), View(_target)),
      IrIntrinsicOp.StreamSeek => Op(op, IrType.Void, Ref(stream), new IrConst(IrType.I64, 0)),
      IrIntrinsicOp.StreamPos or IrIntrinsicOp.StreamLen => Op(op, IrType.U64, Ref(stream)),
      _ => Op(op, IrType.Void, Ref(stream))
    };
    var module = Program([stream], declare, new IrExprStmt(Op(IrIntrinsicOp.StreamClose, IrType.Void, Ref(stream))), new IrExprStmt(after));
    Assert.That(Run(module, Bytes(1, 2), 2, 0).Trap, Is.EqualTo(op == IrIntrinsicOp.StreamClose ? null : IrTrap.InvalidOperation));
  }

  // ---------------------------------------------------------------- the verifier (rows 2, 8, 9)

  private static IrExpr Use(IrIntrinsicOp op, IrLocal stream, IrLocal view) => op switch {
    IrIntrinsicOp.StreamRead => Op(op, IrType.I64, Ref(stream), Ref(view)),
    IrIntrinsicOp.StreamReadExact or IrIntrinsicOp.StreamWrite => Op(op, IrType.Void, Ref(stream), Ref(view)),
    IrIntrinsicOp.StreamSeek => Op(op, IrType.Void, Ref(stream), new IrConst(IrType.I64, 0)),
    IrIntrinsicOp.StreamPos or IrIntrinsicOp.StreamLen => Op(op, IrType.U64, Ref(stream)),
    _ => Op(op, IrType.Void, Ref(stream))
  };

  private static IReadOnlyList<Diagnostic> Verify(IrExpr operation, IrLocal stream, IrLocal view)
    => IrVerifier.Verify(new IrModule("Streams", [new IrFunction("F", true, IrType.Void, [stream, view], [], new IrBlock([new IrExprStmt(operation)]))]));

  private static readonly IrIntrinsicOp[] _uses = [
    IrIntrinsicOp.StreamRead, IrIntrinsicOp.StreamReadExact, IrIntrinsicOp.StreamWrite, IrIntrinsicOp.StreamSeek,
    IrIntrinsicOp.StreamPos, IrIntrinsicOp.StreamLen, IrIntrinsicOp.StreamFlush, IrIntrinsicOp.StreamClose
  ];

  /// <summary>Rows 2 and 8: over every set of capabilities, each operation verifies exactly when its type has what <see cref="IrStreams.Requires"/> names, and PLY0170 names each missing letter.</summary>
  [Test]
  public void TheCapabilityMatrix_IsWhatRequiresSays() {
    var view = new IrLocal("v", IrType.Span(IrType.U8));
    var cells = 0;
    for (var bits = 0; bits <= (int)IrStreamCapabilities.All; ++bits) {
      var capabilities = (IrStreamCapabilities)bits;
      var stream = new IrLocal("s", Stream(capabilities));
      foreach (var op in _uses) {
        var missing = IrStreams.Requires(op) & ~capabilities;
        var diagnostics = Verify(Use(op, stream, view), stream, view);
        Assert.That(diagnostics.Select(diagnostic => diagnostic.Message),
          Is.EqualTo(IrStreams.Letters(missing).Select(letter => $"'{op}' needs capability '{letter}', stream type is {stream.Type}")), $"{op} on {stream.Type}");
        Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Has.All.EqualTo("PLY0170"));
        ++cells;
      }
    }

    Assert.That(cells, Is.EqualTo(16 * 8));
  }

  /// <summary>The table the matrix is held to, as the issue states it: read and ReadExact need r, write w, seek and position s, the length l, the rest nothing.</summary>
  [Test]
  public void Requires_IsTheTableOfTheIssue() {
    Assert.That(IrStreams.Operations.Select(op => (op, IrStreams.Letters(IrStreams.Requires(op)))), Is.EqualTo(new[] {
      (IrIntrinsicOp.StreamOver, ""), (IrIntrinsicOp.StreamRead, "r"), (IrIntrinsicOp.StreamReadExact, "r"), (IrIntrinsicOp.StreamWrite, "w"),
      (IrIntrinsicOp.StreamSeek, "s"), (IrIntrinsicOp.StreamPos, "s"), (IrIntrinsicOp.StreamLen, "l"), (IrIntrinsicOp.StreamFlush, ""),
      (IrIntrinsicOp.StreamClose, ""), (IrIntrinsicOp.StreamRestrict, "")
    }));
    Assert.Throws<ArgumentOutOfRangeException>(() => IrStreams.Requires(IrIntrinsicOp.Abs));
  }

  /// <summary>Row 8: the four missing capabilities of the test design, each PLY0170 naming its letter.</summary>
  [TestCase(IrIntrinsicOp.StreamSeek, R, "s")]
  [TestCase(IrIntrinsicOp.StreamWrite, R, "w")]
  [TestCase(IrIntrinsicOp.StreamRead, W, "r")]
  [TestCase(IrIntrinsicOp.StreamLen, R | W | S, "l")]
  public void AMissingCapability_IsPLY0170(IrIntrinsicOp op, IrStreamCapabilities capabilities, string letter) {
    var (stream, view) = (new IrLocal("s", Stream(capabilities)), new IrLocal("v", IrType.Span(IrType.U8)));
    var diagnostic = Verify(Use(op, stream, view), stream, view).Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY0170", $"'{op}' needs capability '{letter}', stream type is {stream.Type}")));
  }

  /// <summary>Row 9: a view of u16 into a stream of u8 is PLY0171, for a read, an exact read and a write.</summary>
  [TestCase(IrIntrinsicOp.StreamRead)]
  [TestCase(IrIntrinsicOp.StreamReadExact)]
  [TestCase(IrIntrinsicOp.StreamWrite)]
  public void AnotherElementType_IsPLY0171(IrIntrinsicOp op) {
    var (stream, view) = (new IrLocal("s", Stream(R | W)), new IrLocal("v", IrType.Span(IrType.U16)));
    var diagnostic = Verify(Use(op, stream, view), stream, view).Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY0171", $"'{op}' transfers u16 elements through a stream of u8")));
  }

  /// <summary>A stream over a read-only view states no w; one over a view of another type than its own is PLY0171; a restriction to a capability the stream lacks, or to another type, is refused.</summary>
  [Test]
  public void StreamOverAndRestrict_StateNoMoreThanTheyHave() {
    var view = new IrLocal("v", IrType.ReadOnlySpan(IrType.U8));
    var writable = new IrLocal("w", IrType.Span(IrType.U8));
    var stream = new IrLocal("s", Stream(R | S));
    IReadOnlyList<string> Messages(IrExpr expression) => [.. IrVerifier.Verify(new IrModule("Streams", [new IrFunction("F", true, IrType.Void, [view, writable, stream], [], new IrBlock([new IrExprStmt(expression)]))]))
      .Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}")];

    Assert.That(Messages(Op(IrIntrinsicOp.StreamOver, Stream(IrStreamCapabilities.All), Ref(view))),
      Is.EqualTo(new[] { "PLY0170 'StreamOver' needs capability 'w', the view readonly span<u8> is read-only" }));
    Assert.That(Messages(Op(IrIntrinsicOp.StreamOver, Stream(IrStreamCapabilities.All), Ref(writable))), Is.Empty);
    Assert.That(Messages(Op(IrIntrinsicOp.StreamOver, Stream(R), Ref(view))), Is.Empty);
    Assert.That(Messages(Op(IrIntrinsicOp.StreamOver, Stream(R, IrType.I8), Ref(view))),
      Is.EqualTo(new[] { "PLY0171 'StreamOver' transfers u8 elements through a stream of i8" }));
    Assert.That(Messages(Op(IrIntrinsicOp.StreamRestrict, Stream(R), Ref(stream))), Is.Empty);
    Assert.That(Messages(Op(IrIntrinsicOp.StreamRestrict, Stream(R | W | L), Ref(stream))), Is.EqualTo(new[] {
      "PLY0170 'StreamRestrict' needs capability 'w', stream type is stream<u8, rs>", "PLY0170 'StreamRestrict' needs capability 'l', stream type is stream<u8, rs>"
    }));
    Assert.That(Messages(Op(IrIntrinsicOp.StreamRestrict, Stream(R, IrType.I8), Ref(stream))),
      Is.EqualTo(new[] { "PLY0171 'StreamRestrict' transfers i8 elements through a stream of u8" }));
  }

  /// <summary>A stream over or into a volatile view is refused: its accesses are single, a stream moves many (PLY4024).</summary>
  [Test]
  public void AVolatileView_IsRefused() {
    var view = new IrLocal("v", IrType.Span(IrType.U8).Volatile());
    var stream = new IrLocal("s", Stream(R | W));
    var module = new IrModule("Streams", [new IrFunction("F", true, IrType.Void, [view, stream], [], new IrBlock([
      new IrExprStmt(Op(IrIntrinsicOp.StreamOver, Stream(R), Ref(view))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamWrite, IrType.Void, Ref(stream), Ref(view)))
    ]))]);
    Assert.That(IrVerifier.Verify(module).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY4024", "PLY4024" }));
  }

  /// <summary>An operation of another shape is ill-typed IR, reported once as such and not as a capability.</summary>
  [TestCase(IrIntrinsicOp.StreamRead, "i32")]
  [TestCase(IrIntrinsicOp.StreamPos, "i64")]
  [TestCase(IrIntrinsicOp.StreamOver, "u8")]
  public void AnotherShape_IsIllTypedIR(IrIntrinsicOp op, string result) {
    var type = result switch { "i32" => IrType.I32, "i64" => IrType.I64, _ => IrType.U8 };
    var (stream, view) = (new IrLocal("s", Stream(IrStreamCapabilities.None)), new IrLocal("v", IrType.Span(IrType.U8)));
    var operation = op == IrIntrinsicOp.StreamOver ? Op(op, type, Ref(view)) : op == IrIntrinsicOp.StreamRead ? Op(op, type, Ref(stream), Ref(view)) : Op(op, type, Ref(stream));
    Assert.That(Verify(operation, stream, view).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0100" }));
  }

  // ---------------------------------------------------------------- the boundary, models and values

  /// <summary>A host model crosses as a stream of its type when it has every capability the type states; one that lacks one, or holds another type, is no argument.</summary>
  [Test]
  public void AHostModel_CrossesWhenItHasTheCapabilities() {
    var stream = new IrLocal("s", Stream(R | S));
    var module = Given(stream, IrType.U64, [], new IrReturn(Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream))));
    Verified(module);
    Assert.That(IrInterpreter.Call(module, "F", [new MemoryStreamModel(Bytes(1), IrType.U8, false)]), Is.EqualTo(0UL));
    var chunked = new ChunkedStreamModel(new MemoryStreamModel(Bytes(1), IrType.U8, false), 1);
    Assert.That(IrInterpreter.Call(module, "F", [chunked]), Is.EqualTo(0UL));
    Assert.Throws<ArgumentException>(() => IrInterpreter.Call(module, "F", [new OnlyReads()]));
    Assert.Throws<ArgumentException>(() => IrInterpreter.Call(module, "F", [new MemoryStreamModel(new sbyte[1], IrType.I8, false)]));
    Assert.Throws<ArgumentException>(() => IrInterpreter.Call(module, "F", [Bytes(1)]));
  }

  /// <summary>A stream returned to the host is its model; StreamRestrict gives the same stream with fewer capabilities in its type.</summary>
  [Test]
  public void AStream_IsReturnedAsItsModel_AndRestrictKeepsIt() {
    var stream = new IrLocal("s", Stream(IrStreamCapabilities.All));
    var module = Given(stream, Stream(R), [], new IrReturn(Op(IrIntrinsicOp.StreamRestrict, Stream(R), Ref(stream))));
    Verified(module);
    var model = new MemoryStreamModel(new byte[2], IrType.U8, true);
    Assert.That(IrInterpreter.Call(module, "F", [model]), Is.SameAs(model));
  }

  /// <summary>A stream of f64 moves the values with all their bits, NaN payloads and the sign of zero among them.</summary>
  [Test]
  public void AStreamOfDoubles_KeepsEveryBit() {
    var (data, target) = (new IrLocal("data", IrType.Array(IrType.F64)), new IrLocal("dst", IrType.Array(IrType.F64)));
    var stream = new IrLocal("s", Stream(R | W | S, IrType.F64));
    var module = new IrModule("Streams", [new IrFunction("F", true, IrType.I64, [data, target], [stream], new IrBlock([
      new IrDeclare(stream, Op(IrIntrinsicOp.StreamOver, stream.Type, View(data))),
      new IrReturn(Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), View(target)))
    ]))]);
    Verified(module);
    var values = new[] { -0.0, BitConverter.Int64BitsToDouble(0x7FF8_0000_0000_1234), double.Epsilon };
    var read = new double[3];
    Assert.That(IrInterpreter.Call(module, "F", [values, read]), Is.EqualTo(3L));
    Assert.That(read.Select(BitConverter.DoubleToInt64Bits), Is.EqualTo(values.Select(BitConverter.DoubleToInt64Bits)));
  }

  /// <summary>A model that implements nothing but reads: every other operation traps with UnsupportedOperation, flushing and closing do nothing.</summary>
  private sealed class OnlyReads() : IrStreamModel(IrType.U8, IrStreamCapabilities.Read) {
    protected override int ReadCore(object[] buffer) {
      buffer[0] = 42L;
      return 1;
    }
  }

  /// <summary>The defaults of a model, and the arguments its constructors refuse.</summary>
  [Test]
  public void TheModels_RefuseWhatTheyCannotDo() {
    var only = new OnlyReads();
    Assert.That(only.Read(new object[2]), Is.EqualTo(1));
    Assert.That(only.Read([]), Is.Zero);
    Assert.That(Assert.Throws<IrTrapException>(() => only.Write([1L]))!.Trap, Is.EqualTo(IrTrap.UnsupportedOperation));
    Assert.That(Assert.Throws<IrTrapException>(() => only.Seek(0))!.Trap, Is.EqualTo(IrTrap.UnsupportedOperation));
    Assert.That(Assert.Throws<IrTrapException>(() => _ = only.Position)!.Trap, Is.EqualTo(IrTrap.UnsupportedOperation));
    Assert.That(Assert.Throws<IrTrapException>(() => _ = only.Length)!.Trap, Is.EqualTo(IrTrap.UnsupportedOperation));
    only.Flush();
    only.Close();
    only.Close();
    Assert.That(only.IsClosed, Is.True);
    Assert.That(Assert.Throws<IrTrapException>(() => only.Read(new object[1]))!.Trap, Is.EqualTo(IrTrap.InvalidOperation));

    var readOnly = new MemoryStreamModel(Bytes(1, 2), IrType.U8, false);
    Assert.That((readOnly.Capabilities, readOnly.Element), Is.EqualTo((R | S | L, IrType.U8)));
    Assert.That(Assert.Throws<IrTrapException>(() => readOnly.Write([1L]))!.Trap, Is.EqualTo(IrTrap.UnsupportedOperation));
    var chunked = new ChunkedStreamModel(new MemoryStreamModel(new byte[4], IrType.U8, true), 2);
    chunked.Write([1L, 2L, 3L]);
    chunked.Seek(0);
    chunked.Flush();
    Assert.That((chunked.Position, chunked.Length, chunked.Capabilities), Is.EqualTo((0L, 4L, IrStreamCapabilities.All)));
    chunked.Close();
    Assert.That(Assert.Throws<IrTrapException>(() => _ = chunked.Length)!.Trap, Is.EqualTo(IrTrap.InvalidOperation));

    Assert.Throws<ArgumentOutOfRangeException>(() => _ = new ChunkedStreamModel(readOnly, 0));
    Assert.Throws<ArgumentNullException>(() => _ = new ChunkedStreamModel(null!, 1));
    Assert.Throws<ArgumentNullException>(() => _ = new MemoryStreamModel(null!, IrType.U8, false));
    Assert.Throws<ArgumentNullException>(() => _ = new MemoryStreamModel(new byte[1], null!, false));
    Assert.Throws<ArgumentException>(() => _ = new MemoryStreamModel(new byte[1], IrType.U16, false));
    Assert.Throws<ArgumentException>(() => _ = new MemoryStreamModel(new string[1], IrType.String, false));
    Assert.Throws<ArgumentNullException>(() => only.Read(null!));
    Assert.Throws<ArgumentNullException>(() => only.Write(null!));
  }

  /// <summary>The type: its spelling, its identity with its capabilities, and the values it may hold.</summary>
  [Test]
  public void TheType_SpellsItsCapabilities() {
    Assert.That(Stream(R | S | L).ToString(), Is.EqualTo("stream<u8, rsl>"));
    Assert.That(Stream(IrStreamCapabilities.All, IrType.I16).ToString(), Is.EqualTo("stream<i16, rwsl>"));
    Assert.That(Stream(IrStreamCapabilities.None).ToString(), Is.EqualTo("stream<u8>"));
    Assert.That(Stream(R), Is.Not.EqualTo(Stream(R | S)));
    Assert.That(IrType.Stream(IrType.U8, R), Is.EqualTo(Stream(R)));
    Assert.That((Stream(R).IsStream, IrType.U8.IsStream, IrType.U8.Capabilities), Is.EqualTo((true, false, IrStreamCapabilities.None)));
    Assert.That((Stream(R).IsStorable, IrType.Stream(IrType.String, R).IsStorable), Is.EqualTo((true, false)));
    Assert.That((IrStreams.Over(IrType.Span(IrType.U8)), IrStreams.Over(IrType.ReadOnlySpan(IrType.U8))), Is.EqualTo((IrStreamCapabilities.All, R | S | L)));
    Assert.Throws<ArgumentNullException>(() => IrStreams.Over(null!));
  }

  // ---------------------------------------------------------------- effects, module format and backends

  /// <summary>An operation on a stream is never free of effects, and a function that uses one is the worst case of the effect summary.</summary>
  [Test]
  public void AStreamOperation_IsAnEffect() {
    var stream = new IrLocal("s", Stream(R | S));
    var position = Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream));
    Assert.That(IrPurity.IsSideEffectFree(position), Is.False);
    Assert.That((IrStreams.Touches(position), IrStreams.Touches(Op(IrIntrinsicOp.Abs, IrType.I32, Int(1)))), Is.EqualTo((true, false)));
    var module = Given(stream, IrType.U64, [], new IrReturn(position));
    var effects = IrEffectQuery.Of(module, "F");
    Assert.That((effects.ReadsEverything, effects.WritesEverything), Is.EqualTo((true, true)));
    Assert.Throws<ArgumentNullException>(() => IrStreams.Touches(null!));
  }

  /// <summary>A module with stream types and operations survives the module format; a set of capabilities with another bit is refused.</summary>
  [Test]
  public void TheModuleFormat_RoundTripsStreams() {
    var (stream, declare) = Over(R | S | L, readOnly: true);
    var restricted = new IrLocal("r", Stream(R));
    var module = Program([stream, restricted], declare,
      new IrDeclare(restricted, Op(IrIntrinsicOp.StreamRestrict, restricted.Type, Ref(stream))),
      Logged(0, Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(restricted), View(_target))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamClose, IrType.Void, Ref(stream))));
    Verified(module);
    var written = IrModuleFormat.Write(module);
    var read = IrModuleFormat.Read(written);
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(written));
    Assert.That(read.Functions[0].Locals.Select(local => local.Type.ToString()), Is.EqualTo(new[] { "stream<u8, rsl>", "stream<u8, r>" }));

    // The capabilities follow the stream's element type: patch them to a set with a bit of no capability.
    var bytes = (byte[])written.Clone();
    var at = Find(bytes, [(byte)IrTypeKind.Stream, (byte)IrTypeKind.U8, (byte)(R | S | L)]);
    Assert.That(at, Is.GreaterThanOrEqualTo(0));
    bytes[at + 2] = 16;
    // The header is the magic, the version, the checksum of the payload and its length.
    const int header = 8 + 4 + 32 + 4;
    System.Security.Cryptography.SHA256.HashData(bytes.AsSpan(header)).CopyTo(bytes.AsSpan(12));
    Assert.That(Assert.Throws<InvalidDataException>(() => IrModuleFormat.Read(bytes))!.Message, Does.Contain("16 is no set of stream capabilities"));
  }

  private static int Find(byte[] bytes, byte[] pattern) {
    for (var index = 0; index + pattern.Length <= bytes.Length; ++index)
      if (bytes.AsSpan(index, pattern.Length).SequenceEqual(pattern))
        return index;

    return -1;
  }

  private static IEnumerable<TestCaseData> Backends() {
    yield return new TestCaseData("batch", (Func<IrModule, IReadOnlyList<Diagnostic>>)BatchEmitter.Check);
    yield return new TestCaseData("dos batch", (Func<IrModule, IReadOnlyList<Diagnostic>>)DosBatchEmitter.Check);
    yield return new TestCaseData("cpp", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => CppEmitter.Check(module)));
    yield return new TestCaseData("csharp", (Func<IrModule, IReadOnlyList<Diagnostic>>)CSharpEmitter.Check);
    yield return new TestCaseData("go", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => GoEmitter.Check(module, GoProfile.Default)));
    yield return new TestCaseData("javascript", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JavaScriptEmitter.Check(module, JavaScriptProfile.Default)));
    yield return new TestCaseData("jvm", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JvmEmitter.Check(module)));
    yield return new TestCaseData("kotlin", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => KotlinEmitter.Check(module, KotlinProfile.Default)));
    yield return new TestCaseData("msil", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => MsilEmitter.Check(module)));
    yield return new TestCaseData("perl", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PerlEmitter.Check(module)));
    yield return new TestCaseData("python", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PythonEmitter.Check(module, PythonProfile.Default)));
    yield return new TestCaseData("rust", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => RustEmitter.Check(module, RustProfile.Default)));
    yield return new TestCaseData("vbscript", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VBScriptEmitter.Check(module)));
    yield return new TestCaseData("visual basic", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VisualBasicEmitter.Check(module, VisualBasicProfile.Default)));
    yield return new TestCaseData("powerbasic", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PowerBasicEmitter.Check(module, PowerBasicProfile.Default)));
  }

  /// <summary>Every backend refuses a function that uses a stream until it has a target form, naming the function.</summary>
  [TestCaseSource(nameof(Backends))]
  public void EveryBackend_RefusesStreams(string backend, Func<IrModule, IReadOnlyList<Diagnostic>> check) {
    var (stream, declare) = Over(R, readOnly: true);
    var diagnostics = check(Program([stream], declare));
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Message + " " + diagnostic.Cause), Has.Some.Contains("stream").And.Some.Contains("F"), backend);
  }

  /// <summary>What a backend refuses: every function with a stream parameter, local, result or operation.</summary>
  [Test]
  public void Of_NamesTheFunctionsThatUseStreams() {
    var stream = new IrLocal("s", Stream(R));
    var module = new IrModule("M", [
      new IrFunction("Plain", true, IrType.Void, [], [], new IrBlock([])),
      new IrFunction("Takes", true, IrType.Void, [stream], [], new IrBlock([])),
      new IrFunction("Gives", true, Stream(R), [stream], [], new IrBlock([new IrReturn(Ref(stream))])),
      new IrFunction("Closes", true, IrType.Void, [stream], [], new IrBlock([new IrExprStmt(Op(IrIntrinsicOp.StreamClose, IrType.Void, Ref(stream)))])),
      .. Program([], new IrExprStmt(Op(IrIntrinsicOp.StreamOver, Stream(R), View(_data)))).Functions
    ]);
    Assert.That(IrStreams.Of(module), Is.EqualTo(new[] { "Takes", "Gives", "Closes", "F" }));
    Assert.Throws<ArgumentNullException>(() => IrStreams.Of(null!));
    Assert.Throws<ArgumentNullException>(() => IrStreams.Uses(null!));
  }

}
