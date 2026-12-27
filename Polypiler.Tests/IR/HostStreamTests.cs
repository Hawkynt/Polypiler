using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// A file of the host as a stream of bytes (#2745, ADR 0010): <see cref="IrHostOp.StreamOpen"/> and
/// <see cref="IrHostOp.StreamCreate"/> in the interpreter against a fixed host, their types, rows and
/// format, and the C# backend that writes a stream of bytes as a <c>System.IO.Stream</c> in every profile,
/// with the refusals of what it does not write.
/// </summary>
[TestFixture]
public sealed class HostStreamTests {

  private static readonly IrType _read = IrHostFiles.ReadStreamType;
  private static readonly IrType _write = IrHostFiles.WriteStreamType;

  private static IrStrConst S(string text) => new(text);

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrConst I64(long value) => new(IrType.I64, value);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic View(IrLocal array) => Op(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), Ref(array));

  private static FixedHost Host() {
    var host = new FixedHost([], new Dictionary<string, string>());
    var file = host.Open("five.bin", IrHostMode.Write);
    file.Write([1, 2, 3, 4, 255]);
    file.Close();
    host.AddDirectory("d");
    return host;
  }

  /// <summary>
  /// A function that opens <c>five.bin</c>, reads 2 bytes, seeks to 4, reads 2 into a buffer of 3 and
  /// once more at the end, and gives the counts, the bytes, the position and the length; then copies
  /// what it read to <c>copy.bin</c> through a stream it creates, restricted, flushed and closed.
  /// </summary>
  private static IrModule Every(string directory = "") {
    var input = new IrLocal("input", _read);
    var output = new IrLocal("output", _write);
    var buffer = new IrLocal("buffer", IrHostFiles.Bytes);
    var log = new IrLocal("log", IrType.String);
    IrExpr Text(IrExpr value) => Op(IrIntrinsicOp.FormatDotNet, IrType.String, value);
    IrStmt Append(IrExpr value) => new IrAssign(log, Op(IrIntrinsicOp.StrConcat, IrType.String, Ref(log), Text(value), S(" ")));
    var restricted = Op(IrIntrinsicOp.StreamRestrict, IrType.Stream(IrType.U8, IrStreamCapabilities.Read), Ref(input));
    return new IrModule("HostStreams", [new IrFunction("Run", true, IrType.String, [], [input, output, buffer, log], new IrBlock([
      new IrDeclare(log, S("")),
      new IrDeclare(input, IrHost.Of(IrHostOp.StreamOpen, S(directory + "five.bin"))),
      new IrDeclare(buffer, new IrNewArray(IrHostFiles.Bytes, I32(2))),
      Append(Op(IrIntrinsicOp.StreamRead, IrType.I64, restricted, View(buffer))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(input), I64(4))),
      Append(Op(IrIntrinsicOp.StreamPos, IrType.U64, Ref(input))),
      new IrAssign(buffer, new IrNewArray(IrHostFiles.Bytes, I32(3))),
      Append(Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(input), View(buffer))),
      Append(Op(IrIntrinsicOp.StreamRead, IrType.I64, Ref(input), View(buffer))),
      Append(new IrArrayLoad(Ref(buffer), I32(0))),
      Append(Op(IrIntrinsicOp.StreamLen, IrType.U64, Ref(input))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamSeek, IrType.Void, Ref(input), I64(1))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamReadExact, IrType.Void, Ref(input), View(buffer))),
      Append(new IrArrayLoad(Ref(buffer), I32(2))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamClose, IrType.Void, Ref(input))),
      new IrDeclare(output, IrHost.Of(IrHostOp.StreamCreate, S(directory + "copy.bin"))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamWrite, IrType.Void, Ref(output), View(buffer))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamWrite, IrType.Void, Ref(output), Op(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), Ref(buffer)))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamFlush, IrType.Void, Ref(output))),
      new IrExprStmt(Op(IrIntrinsicOp.StreamClose, IrType.Void, Ref(output))),
      new IrReturn(Ref(log))
    ]))]);
  }

  private static object? Run(IrModule module, FixedHost host) => IrInterpreter.InstantiateHosted(module, host).Call("Run", []);

  /// <summary>A function that gives the stream its one operation makes.</summary>
  private static IrModule Making(IrHostOp op, string path) {
    var type = IrHostOperations.TypeOf(op);
    return new IrModule("HostStreams", [new IrFunction("Run", true, type, [], [], new IrBlock([new IrReturn(IrHost.Of(op, S(path)))]))]);
  }

  [Test]
  public void AFileStream_ReadsSeeksAndWrites() {
    var host = Host();
    Assert.That(IrVerifier.Verify(Every()).Select(problem => problem.Message), Is.Empty);
    Assert.That(Run(Every(), host), Is.EqualTo("2 4 1 0 255 5 4 "));
    Assert.That(host.Files["copy.bin"], Is.EqualTo(new byte[] { 2, 3, 4, 2, 3, 4 }));
  }

  [Test]
  public void TheModuleFormat_KeepsTheStreamsOfFiles() {
    var written = IrModuleFormat.Write(Every());
    Assert.That(IrModuleFormat.Write(IrModuleFormat.Read(written)), Is.EqualTo(written));
    Assert.That(Run(IrModuleFormat.Read(written), Host()), Is.EqualTo("2 4 1 0 255 5 4 "));
  }

  [Test]
  public void AReadStream_PastTheEndReadsNothing_AndRefusesANegativePosition() {
    var model = (IrStreamModel)Run(Making(IrHostOp.StreamOpen, "five.bin"), Host())!;
    model.Seek(9);
    Assert.That((model.Read(new object[2]), model.Position, model.Length), Is.EqualTo((0, 9L, 5L)));
    Assert.That(Assert.Throws<IrTrapException>(() => model.Seek(-1))!.Trap, Is.EqualTo(IrTrap.ArgumentOutOfRange));
    model.Close();
    Assert.That(Assert.Throws<IrTrapException>(() => model.Read(new object[1]))!.Trap, Is.EqualTo(IrTrap.InvalidOperation));
  }

  [Test]
  public void AWriteStream_WritesInOrder_AndReadsNothing() {
    var host = Host();
    var model = (IrStreamModel)Run(Making(IrHostOp.StreamCreate, "five.bin"), host)!;
    Assert.That(host.Files["five.bin"], Is.Empty);
    model.Write([7L, 256L + 8]);
    Assert.That(host.Files["five.bin"], Is.EqualTo(new byte[] { 7, 8 }));
    Assert.That(Assert.Throws<IrTrapException>(() => model.Read(new object[1]))!.Trap, Is.EqualTo(IrTrap.UnsupportedOperation));
    Assert.That(Assert.Throws<IrTrapException>(() => model.Seek(0))!.Trap, Is.EqualTo(IrTrap.UnsupportedOperation));
    Assert.That(model.Capabilities, Is.EqualTo(IrStreamCapabilities.Write));
  }

  // A missing file and a directory fail as an open to read or to write does, with the kind of the failure.
  [TestCase(IrHostOp.StreamOpen, "none.bin", "No such file or directory")]
  [TestCase(IrHostOp.StreamOpen, "d", "Is a directory")]
  [TestCase(IrHostOp.StreamCreate, "d", "Is a directory")]
  [TestCase(IrHostOp.StreamCreate, "none/x.bin", "No such file or directory")]
  public void AFileTheHostCannotOpen_IsAnIoError(IrHostOp op, string path, string message) {
    var thrown = Assert.Throws<IrException>(() => Run(Making(op, path), Host()))!;
    Assert.That((thrown.Class, thrown.Message), Is.EqualTo((IrExceptionClass.IoError, message)));
  }

  [TestCase(IrHostOp.StreamOpen, "stream<u8, rsl>")]
  [TestCase(IrHostOp.StreamCreate, "stream<u8, w>")]
  public void TheOperations_AreOfTheFiles_AndOfTheirStreamType(IrHostOp op, string type) {
    Assert.That((IrHostOperations.TypeOf(op).ToString(), IrHostOperations.IsFile(op), IrHostOperations.IsClock(op), IrHostEffects.Declares(op)), Is.EqualTo((type, true, false, true)));
    Assert.That(IrHostOperations.Name(op), Is.EqualTo("Host" + op));
    Assert.That(IrHostOperations.Problem(IrHost.Of(op, S("a"))), Is.Null);
    Assert.That(IrHostOperations.Problem(IrHost.Of(op)), Is.EqualTo($"Host{op} takes 1 operands, not 0"));
    Assert.That(IrHostEffects.Of(IrHost.Of(op, S("a"))) is { Allocates: true, MayTrap: true });
  }

  private static IEnumerable<CSharpProfile> CSharpProfiles => CSharpProfile.All;

  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_EveryProfile_WritesTheStreamsItsCompilerAccepts(CSharpProfile profile) {
    Assert.That(CSharpEmitter.Check(Every(), profile), Is.Empty);
    var text = CSharpEmitter.Emit(Every(), profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  [Test]
  public void CSharp_WritesAStreamAsASystemIoStream() {
    var spans = CSharpEmitter.Emit(Every(), CSharpProfile.Net100).Single().Content;
    Assert.That(spans, Does.Contain("var input = HostFile.StreamOpen(\"five.bin\");").And.Contain("StreamReadExactSpan(global::System.IO.Stream stream,").And.Contain("HostFile.StreamCreate(\"copy.bin\")")
      .And.Contain("(long)input.Read(").And.Contain("(ulong)input.Position").And.Contain("(ulong)input.Length").And.Contain("output.Write(")
      .And.Contain("output.Flush()").And.Contain("input.Close()").And.Contain("StreamSeek(input, 4)").And.Contain("StreamReadExactSpan(input,"));
    var segments = CSharpEmitter.Emit(Every(), CSharpProfile.Net20).Single().Content;
    Assert.That(segments, Does.Contain("StreamReadSegment(input,").And.Contain("StreamReadExactSegment(input,").And.Contain("StreamWriteSegment(output,"));
  }

  [Test]
  public void CSharp_RunsTheStreamsOfFiles_AsTheInterpreter() {
    var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "host-streams-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      File.WriteAllBytes(Path.Combine(directory, "five.bin"), [1, 2, 3, 4, 255]);
      var build = GeneratedCSharp.Compile(CSharpEmitter.Emit(Every(directory + "/"), CSharpProfile.Net100).Single().Content, false);
      Assert.That(build.Outcome(new PrototypeCall("Run", [])), Does.Contain("2 4 1 0 255 5 4 "));
      Assert.That(File.ReadAllBytes(Path.Combine(directory, "copy.bin")), Is.EqualTo(new byte[] { 2, 3, 4, 2, 3, 4 }));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>A stream of other values than bytes, and one over a view, have no form in C#.</summary>
  [Test]
  public void CSharp_RefusesAStreamOfIntegers_AndAStreamOverAView() {
    var integers = new IrLocal("s", IrType.Stream(IrType.I32, IrStreamCapabilities.Read));
    var data = new IrLocal("data", IrHostFiles.Bytes);
    var module = new IrModule("M", [
      new IrFunction("Integers", true, IrType.Void, [integers], [], new IrBlock([new IrExprStmt(Op(IrIntrinsicOp.StreamClose, IrType.Void, Ref(integers)))])),
      new IrFunction("Over", true, IrType.Void, [data], [], new IrBlock([new IrExprStmt(Op(IrIntrinsicOp.StreamOver, IrType.Stream(IrType.U8, IrStreamCapabilities.Read), View(data)))])),
      new IrFunction("Bytes", true, IrType.Void, [], [], new IrBlock([new IrExprStmt(Op(IrIntrinsicOp.StreamClose, IrType.Void, IrHost.Of(IrHostOp.StreamOpen, S("a"))))]))
    ]);
    Assert.That(CSharpEmitter.Check(module, CSharpProfile.Net100).Select(problem => problem.Message + " " + problem.Cause),
      Is.EquivalentTo(new[] { "'stream' cannot be expressed in C# profile 'net10.0' in Integers", "'stream' cannot be expressed in C# profile 'net10.0' in Over" }));
  }

  [Test]
  public void CSharp_WithoutTheFiles_RefusesEachOperationOnce() {
    var table = new CSharpCapabilities(CSharpCapabilities.Default.Rows.Where(row => row.Name != CSharpHostRows.Files));
    Assert.That(CSharpEmitter.Check(Every(), CSharpProfile.Net100, table).Select(problem => problem.Message),
      Is.EquivalentTo(new[] { "HostStreamOpen", "HostStreamCreate" }.Select(name => $"host operation '{name}' cannot be expressed in profile 'net10.0': it has no file system")));
  }

  [Test]
  public void JavaScript_RefusesTheStreams()
    => Assert.That(JavaScriptEmitter.Check(Every(), JavaScriptProfile.Default).Select(problem => problem.Message + " " + problem.Cause), Has.Some.Contains("stream").And.Some.Contains("Run"));

}
