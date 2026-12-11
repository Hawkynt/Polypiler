using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The bindings of <c>tests/features/ir/ir-stream.feature</c> (#378). The issue's text form is the old text IR;
/// each step builds the tree the repository has for it (<c>docs/reference/streams.md</c>): a function whose
/// stream is made by <c>StreamOver</c> of a read-only view of its data, or handed in as an
/// <see cref="IrStreamModel"/>, and which logs what each operation gives.
/// </summary>
[Binding, Scope(Feature = "Streams")]
public sealed class StreamSteps {

  private static readonly IrLocal _data = new("data", IrType.Array(IrType.U8));
  private static readonly IrLocal _target = new("dst", IrType.Array(IrType.U8));
  private static readonly IrLocal _log = new("log", IrType.Array(IrType.I64));
  private static readonly IrLocal _snapshots = new("held", IrType.Array(IrType.U8));

  private byte[] _bytes = [];
  private int _destination;
  private IrStreamModel? _model;
  private IrType _type = IrType.Stream(IrType.U8, IrStreamCapabilities.Read | IrStreamCapabilities.Seek | IrStreamCapabilities.Length);
  private long[] _logged = [];
  private byte[] _held = [];
  private byte[] _filled = [];
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrConst Int(long value) => new(IrType.I32, value);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrIntrinsic Span(IrLocal array, int start, int count) => Op(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), Ref(array), Int(start), Int(count));

  private static byte[] Bytes(string list) => [.. list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(value => byte.Parse(value, CultureInfo.InvariantCulture))];

  private static int Number(string word) => word switch { "once" or "one" => 1, "twice" or "two" => 2, "three" => 3, "four" => 4, _ => int.Parse(word, CultureInfo.InvariantCulture) };

  private static void Verified(IrModule module) => Assert.That(IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message), Is.Empty);

  /// <summary>
  /// Runs F(data, stream?, dst, log, held): the stream is the model when there is one, otherwise <c>StreamOver</c> of a
  /// read-only view of the data; the statements follow.
  /// </summary>
  private IrTrap? Run(Func<IrLocal, IEnumerable<IrStmt>> body, int log, int held) {
    var stream = new IrLocal("s", this._type);
    var parameters = new List<IrLocal> { _data, _target, _log, _snapshots };
    var statements = new List<IrStmt>();
    if (this._model is null)
      statements.Add(new IrDeclare(stream, Op(IrIntrinsicOp.StreamOver, stream.Type, Op(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), Ref(_data)))));
    else
      parameters.Insert(1, stream);

    statements.AddRange(body(stream));
    var module = new IrModule("Streams", [new IrFunction("F", true, IrType.Void, parameters, this._model is null ? [stream] : [], new IrBlock(statements))]);
    Verified(module);
    (this._filled, this._logged, this._held) = (new byte[this._destination], new long[log], new byte[held]);
    object[] arguments = this._model is null ? [this._bytes, this._filled, this._logged, this._held] : [this._bytes, this._model, this._filled, this._logged, this._held];
    try {
      IrInterpreter.Call(module, "F", arguments);
      return null;
    } catch (IrTrapException trap) {
      return trap.Trap;
    }
  }

  [Given("^\"%s = StreamOver\\.stream<u8, rsl> %data\" over the bytes ([\\d, ]+) and a (\\d+)-element destination slice$")]
  public void Over(string bytes, int destination) => (this._bytes, this._destination, this._model) = (Bytes(bytes), destination, null);

  [Given("^a ChunkedStreamModel with chunk (\\d+) over (\\d+) bytes and an (\\d+)-element destination$")]
  public void Chunked(int chunk, int count, int destination) {
    this._bytes = [.. Enumerable.Range(1, count).Select(value => (byte)value)];
    this._destination = destination;
    this._type = IrType.Stream(IrType.U8, IrStreamCapabilities.Read);
    this._model = new ChunkedStreamModel(new MemoryStreamModel(this._bytes, IrType.U8, false), chunk);
  }

  [Given("^the same chunked stream over (\\d+) bytes$")]
  public void SameChunked(int count) => this.Chunked(3, count, count);

  [Given("^the 5-byte stream above$")]
  public void FiveBytes() => this.Over("10, 20, 30, 40, 50", 2);

  [When("^StreamRead is interpreted (\\w+) times$")]
  public void Reads(string times) {
    var count = Number(times);
    var seekable = this._type.Capabilities.HasFlag(IrStreamCapabilities.Seek);
    Assert.That(this.Run(stream => Enumerable.Range(0, count).SelectMany(read => new IrStmt[] {
      new IrStore(Ref(_log), Int(read), Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), Span(_target, 0, this._destination))),
      new IrExprStmt(Op(IrIntrinsicOp.ViewCopy, IrType.Void, Span(_target, 0, this._destination), Span(_snapshots, read * this._destination, this._destination)))
    }).Concat(seekable ? [new IrStore(Ref(_log), Int(count), new IrConvert(IrType.I64, Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(stream)), IrConversion.Wrap))] : []),
      count + 1, count * this._destination), Is.Null);
    this._logged = this._logged[..count].Concat(seekable ? [this._logged[count]] : []).ToArray();
  }

  [Then("^the counts are ([\\d, ]+) and the destination held (.+)$")]
  public void CountsAndHeld(string counts, string held) {
    this.Counts(counts);
    var expected = held.Replace("(", "", StringComparison.Ordinal).Replace(")", "", StringComparison.Ordinal);
    Assert.That(this._held, Is.EqualTo(Bytes(expected)));
  }

  [Then("^the counts are ([\\d, ]+)$")]
  public void Counts(string counts) {
    var expected = counts.Split(',', StringSplitOptions.TrimEntries).Select(value => long.Parse(value, CultureInfo.InvariantCulture)).ToArray();
    Assert.That(this._logged.Take(expected.Length), Is.EqualTo(expected));
  }

  [Then("^\"StreamPos\\.u64 %s\" is (\\d+)$")]
  public void Position(long position) => Assert.That(this._logged[^1], Is.EqualTo(position));

  private IrTrap? ReadExact(int count) {
    this._destination = count;
    return this.Run(stream => [new IrExprStmt(Op(IrIntrinsicOp.StreamReadExact, IrType.Void, Ref(stream), Span(_target, 0, count)))], 0, 0);
  }

  [Then("^\"StreamReadExact\\[trap InvalidOperation\\]\" into (\\d+) elements fills all (\\d+)$")]
  public void ExactFills(int count, int filled) {
    Assert.That(this.ReadExact(count), Is.Null);
    Assert.That(this._filled, Is.EqualTo(this._bytes[..filled]));
  }

  [Then("^a following \"StreamReadExact\\[trap InvalidOperation\\]\" into (\\d+) elements? gives the trap (\\w+)$")]
  public void ExactTraps(int count, string trap) => Assert.That(this.ReadExact(count), Is.EqualTo(Enum.Parse<IrTrap>(trap)));

  [When("^\"StreamSeek %s, (\\d+)\" and then StreamRead into (\\d+) elements are interpreted$")]
  public void SeekThenRead(long position, int count) {
    this._destination = count;
    Assert.That(this.Run(stream => [
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, position))),
      new IrStore(Ref(_log), Int(0), Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(stream), Span(_target, 0, count)))
    ], 1, 0), Is.Null);
  }

  [Then("^the destination holds ([\\d, ]+)$")]
  public void Holds(string bytes) => Assert.That(this._filled, Is.EqualTo(Bytes(bytes)));

  [Given("^%s of type (stream<u8, [rwsl]+>)$")]
  public void OfType(string type) {
    var letters = type["stream<u8, ".Length..^1];
    var capabilities = IrStreamCapabilities.None;
    foreach (var letter in letters)
      capabilities |= letter switch { 'r' => IrStreamCapabilities.Read, 'w' => IrStreamCapabilities.Write, 's' => IrStreamCapabilities.Seek, _ => IrStreamCapabilities.Length };

    this._type = IrType.Stream(IrType.U8, capabilities);
    Assert.That(this._type.ToString(), Is.EqualTo(type));
  }

  [When("^\"StreamSeek %s, (\\d+)\" is verified$")]
  public void SeekVerified(long position) => this.Verify(stream => Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(stream), new IrConst(IrType.I64, position)));

  [When("^\"StreamWrite %s, %bytes\" is verified$")]
  public void WriteVerified() => this.Verify(stream => Op(IrIntrinsicOp.StreamWrite, IrType.Void, Ref(stream), Op(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), Ref(_data))));

  private void Verify(Func<IrLocal, IrExpr> operation) {
    var stream = new IrLocal("s", this._type);
    this._diagnostics = IrVerifier.Verify(new IrModule("Streams", [new IrFunction("F", true, IrType.Void, [stream, _data], [], new IrBlock([new IrExprStmt(operation(stream))]))]));
  }

  [Then("^verification fails with (PLY\\d{4}) naming the capability \"(\\w)\"$")]
  public void Fails(string code, string letter) {
    var diagnostic = this._diagnostics.Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo((code, $"'{diagnostic.Message.Split('\'')[1]}' needs capability '{letter}', stream type is {this._type}")));
  }

}
