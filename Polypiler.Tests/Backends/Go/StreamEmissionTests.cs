using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The streams of bytes in Go (#4594): the interface of <c>io</c> for each set of capabilities, a helper for each
/// operation. What they do is run by the Go layer (<c>be-go-streams.feature</c>, <c>GoStreamTests</c>).
/// </summary>
[TestFixture]
public sealed class StreamEmissionTests {

  private const IrStreamCapabilities R_ = IrStreamCapabilities.Read, W = IrStreamCapabilities.Write, S = IrStreamCapabilities.Seek, N = IrStreamCapabilities.Length;

  private static readonly IrLocal _p = L("p", IrHostFiles.Bytes), _n = L("n", IrType.I64);

  private static IrLocal Stream(IrStreamCapabilities can, string name = "s") => L(name, IrType.Stream(IrType.U8, can));

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic View(IrLocal array) => Op(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), R(array));

  private static string Statement(IrExpr value, params IrLocal[] parameters) => Emit(new IrModule("M", [Function("f", IrType.Void, parameters, new IrExprStmt(value), new IrReturn(null))]));

  [TestCase(R_, "io.Reader")]
  [TestCase(W, "io.Writer")]
  [TestCase(S, "io.Seeker")]
  [TestCase(N, "io.Seeker")]
  [TestCase(S | N, "io.Seeker")]
  [TestCase(R_ | W, "io.ReadWriter")]
  [TestCase(R_ | S, "io.ReadSeeker")]
  [TestCase(R_ | N, "io.ReadSeeker")]
  [TestCase(W | S, "io.WriteSeeker")]
  [TestCase(IrStreamCapabilities.All, "io.ReadWriteSeeker")]
  public void AStream_IsTheInterfaceOfItsCapabilities(IrStreamCapabilities can, string type)
    => Assert.That(Emit(Returning(Stream(can).Type, [Stream(can)], R(Stream(can)))), Does.Contain($"import \"io\"\n").And.Contain($"func F(s {type}) {type} {{\n\treturn s\n}}"));

  [Test]
  public void AStreamWithoutCapabilities_IsAnyValue() {
    var stream = Stream(IrStreamCapabilities.None);
    var text = Emit(Returning(stream.Type, [stream], R(stream)));
    Assert.That(text, Does.Contain("func F(s any) any {").And.Not.Contain("import"));
  }

  [Test]
  public void AnOperation_IsAHelper() {
    var (read, write, seek) = (Stream(R_), Stream(W), Stream(S | N));
    Assert.That(Emit(Returning(IrType.I64, [read, _p], Op(IrIntrinsicOp.StreamRead, IrType.I64, R(read), View(_p)))), Does.Contain("return plyReadStream(s, p)\n").And.Contain("func plyReadStream(r io.Reader, p []uint8) int64 {"));
    Assert.That(Statement(Op(IrIntrinsicOp.StreamRead, IrType.I64, R(read), View(_p)), read, _p), Does.Contain("\n\tplyReadStream(s, p)\n"), "its value dropped");
    Assert.That(Statement(Op(IrIntrinsicOp.StreamReadExact, IrType.Void, R(read), View(_p)), read, _p), Does.Contain("\n\tplyReadStreamFully(s, p)\n"));
    Assert.That(Statement(Op(IrIntrinsicOp.StreamWrite, IrType.Void, R(write), View(_p)), write, _p), Does.Contain("\n\tplyWriteStream(s, p)\n"));
    Assert.That(Statement(Op(IrIntrinsicOp.StreamSeek, IrType.Void, R(seek), R(_n)), seek, _n), Does.Contain("\n\tplySeekStream(s, n)\n"));
    Assert.That(Emit(Returning(IrType.U64, [seek], Op(IrIntrinsicOp.StreamPos, IrType.U64, R(seek)))), Does.Contain("return plyStreamPosition(s)\n"));
    Assert.That(Emit(Returning(IrType.U64, [seek], Op(IrIntrinsicOp.StreamLen, IrType.U64, R(seek)))), Does.Contain("return plyStreamLength(s)\n"));
    Assert.That(Statement(Op(IrIntrinsicOp.StreamFlush, IrType.Void, R(write)), write), Does.Contain("\n\tplyFlushStream(s)\n"));
    Assert.That(Statement(Op(IrIntrinsicOp.StreamClose, IrType.Void, R(write)), write), Does.Contain("\n\tplyCloseStream(s)\n"));
  }

  [Test]
  public void AFile_IsOpenedAndCreatedAsAStream() {
    var path = L("path", IrType.String);
    Assert.That(Emit(Returning(IrHostFiles.ReadStreamType, [path], IrHost.Of(IrHostOp.StreamOpen, R(path)))), Does.Contain("func F(path string) io.ReadSeeker {\n\treturn plyOpenStream(path)\n}"));
    Assert.That(Emit(Returning(IrHostFiles.WriteStreamType, [path], IrHost.Of(IrHostOp.StreamCreate, R(path)))), Does.Contain("func F(path string) io.Writer {\n\treturn plyCreateStream(path)\n}"));
    Assert.That(Statement(IrHost.Of(IrHostOp.StreamCreate, R(path)), path), Does.Contain("\n\tplyCreateStream(path)\n"));
  }

  [Test]
  public void ARestriction_IsAConversion_AndNoneForAnOperation() {
    var stream = Stream(IrStreamCapabilities.All);
    var reader = Op(IrIntrinsicOp.StreamRestrict, Stream(R_).Type, R(stream));
    Assert.That(Emit(Returning(reader.Type, [stream], reader)), Does.Contain("return io.Reader(s)\n"));
    Assert.That(Emit(Returning(IrType.I64, [stream, _p], Op(IrIntrinsicOp.StreamRead, IrType.I64, reader, View(_p)))), Does.Contain("return plyReadStream(s, p)\n"));
    Assert.That(Statement(reader, stream), Does.Contain("func F(s io.ReadWriteSeeker) {\n}"), "its value dropped");
  }

  /// <summary>What a read puts into the bytes and where it leaves the stream is seen by what stands behind it, not by what stands in front.</summary>
  [Test]
  public void AReadOfAnElement_StaysInFrontOfTheReadOfTheStream() {
    var stream = Stream(R_);
    var element = new IrConvert(IrType.I64, new IrArrayLoad(R(_p), I(0)));
    var sum = Bin(IrBinaryOp.Add, element, Op(IrIntrinsicOp.StreamRead, IrType.I64, R(stream), View(_p)));
    Assert.That(Emit(Returning(IrType.I64, [stream, _p], sum)), Does.Match(@"\t(\w+) := int64\(p\[0\]\)\n\treturn \1 \+ plyReadStream\(s, p\)\n"));
  }

  /// <summary>The names of the packages of the streams are taken where there is a stream, in a field alone as well, and nowhere else.</summary>
  [Test]
  public void AVariableNamedIo_KeepsItsNameWithoutStreams() {
    var io = L("io", IrType.I32);
    Assert.That(Emit(Returning(IrType.I32, [io], R(io))), Does.Contain("func F(io int32) int32 {").And.Not.Contain("import"));
    var with = Emit(new IrModule("M", [Function("f", IrType.I32, [io, Stream(R_)], new IrReturn(R(io)))]));
    Assert.That(with, Does.Contain("func F(io2 int32, s io.Reader) int32 {").And.Contain("import \"io\"\n"));
    var held = new IrClassType("Held");
    held.Define([new IrField("Stream", Stream(R_).Type, true)]);
    held.DefineMembers([], [], [], []);
    var structure = new IrStructType("Pair");
    structure.Define([new IrField("Stream", Stream(W).Type, true)]);
    foreach (var (type, expected) in new (IrTypeDeclaration, string)[] { (held, "io.Reader"), (structure, "io.Writer") }) {
      var text = Emit(new IrModule("M", [Function("f", IrType.I32, [io], new IrReturn(R(io)))]) { Types = [type] });
      Assert.That(text, Does.Contain("Stream " + expected).And.Contain("func F(io2 int32) int32 {").And.Contain("import \"io\"\n"), type.Name);
    }
  }

  [Test]
  public void AStreamOfOtherValues_AndOneOverAView_AreRefused() {
    var integers = L("s", IrType.Stream(IrType.U16, R_));
    var module = new IrModule("M", [
      Function("Integers", IrType.Void, [integers], new IrReturn(null)),
      Function("Over", IrType.Void, [_p], new IrExprStmt(Op(IrIntrinsicOp.StreamOver, Stream(R_).Type, View(_p))), new IrReturn(null)),
      Function("Bytes", IrType.Void, [Stream(R_)], new IrReturn(null))
    ]);
    Assert.That(GoEmitter.Check(module, GoProfile.Default).Select(problem => problem.Message + " " + problem.Cause),
      Is.EqualTo(new[] { "'stream' cannot be expressed in Go profile 'go1.27' in Integers", "'stream' cannot be expressed in Go profile 'go1.27' in Over" }));
  }

  [Test]
  public void ACatchOfAnInvalidOperation_KnowsTheTextsOfTheStreams() {
    var stream = Stream(R_);
    string Caught(IrIntrinsicOp op, IrType type) => Emit(new IrModule("M", [Function("f", IrType.I32, [stream, _p],
      new IrTry(Block(new IrExprStmt(Op(op, type, R(stream), View(_p)))), [new IrCatch(IrExceptionClass.InvalidOperationException, null, null, Block(new IrReturn(I(1))))], null), new IrReturn(I(0)))]));
    Assert.That(Caught(IrIntrinsicOp.StreamReadExact, IrType.Void), Does.Contain("\"file closed\", \"stream ended\""));
    Assert.That(Caught(IrIntrinsicOp.StreamRead, IrType.I64), Does.Contain("\"file closed\"").And.Not.Contain("stream ended"));
  }

}
