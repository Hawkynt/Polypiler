using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The lowering table of the process, the clock and random numbers of the host (#3059): Go's own function
/// where one call is the operation, a helper where it is more. What they do is run by the Go layer
/// (<c>be-go-host.feature</c>, <c>GoHostTests</c>).
/// </summary>
[TestFixture]
public sealed class HostEmissionTests {

  private static readonly IrLocal _s = L("s", IrType.String), _t = L("t", IrType.I64), _n = L("n", IrType.I32);

  private static string Value(IrHost operation, params IrLocal[] parameters) => Emit(Returning(operation.Type, parameters, operation));

  private static string Statement(IrHost operation, params IrLocal[] parameters)
    => Emit(new IrModule("M", [Function("f", IrType.Void, parameters, new IrExprStmt(operation), new IrReturn(null))]));

  [Test]
  public void Writes_AreThoseOfOs() {
    Assert.That(Statement(IrHost.Of(IrHostOp.WriteOutput, R(_s)), _s), Does.Contain("\n\tos.Stdout.WriteString(s)\n").And.Contain("import \"os\""));
    Assert.That(Statement(IrHost.Of(IrHostOp.WriteError, new IrStrConst("%d\n"))), Does.Contain("\n\tos.Stderr.WriteString(\"%d\\n\")\n"));
  }

  [Test]
  public void WriteOfAStringThatMayBeNull_IsTestedFirst() {
    var module = new IrModule("M", [Function("f", IrType.Void, [_s],
      new IrIf(new IrIsNull(R(_s)), Block(new IrExprStmt(IrHost.Of(IrHostOp.WriteError, new IrStrConst("none")))), null),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, R(_s))), new IrReturn(null))]);
    Assert.That(Emit(module), Does.Contain("\tif s != nil {\n\t\tos.Stdout.WriteString(*s)\n\t}\n"));
    var constant = Statement(IrHost.Of(IrHostOp.WriteOutput, new IrNull(IrType.String)));
    Assert.That(constant, Does.Not.Contain("WriteString"));
  }

  /// <summary>Standard streams of a byte per character (#3977): a helper for both streams.</summary>
  [Test]
  public void WritesOfByteStreams_AreTheHelper() {
    var module = new IrModule("M", [Function("f", IrType.Void, [_s],
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, R(_s))), new IrExprStmt(IrHost.Of(IrHostOp.WriteError, new IrStrConst("\u00C9"))), new IrReturn(null))]) { StandardStreams = IrTextEncoding.Latin1 };
    Assert.That(Emit(module), Does.Contain("\tplyWriteBytes(os.Stdout, s)\n\tplyWriteBytes(os.Stderr, \"\u00C9\")\n").And.Not.Contain("WriteString"));
  }

  [Test]
  public void Exit_IsThatOfOs() {
    Assert.That(Statement(IrHost.Of(IrHostOp.Exit, R(_n)), _n), Does.Contain("\n\tos.Exit(int(n))\n"));
    Assert.That(Statement(IrHost.Of(IrHostOp.Exit, I(3))), Does.Contain("\n\tos.Exit(3)\n"));
  }

  [Test]
  public void Sleep_IsThatOfTime() {
    Assert.That(Statement(IrHost.Of(IrHostOp.Sleep, R(_t)), _t), Does.Contain("\n\ttime.Sleep(time.Duration(t))\n").And.Contain("import \"time\""));
    Assert.That(Statement(IrHost.Of(IrHostOp.Sleep, C(IrType.I64, 5))), Does.Contain("\n\ttime.Sleep(5)\n"));
  }

  [Test]
  public void Clocks_AreThoseOfTime() {
    Assert.That(Value(IrHost.Of(IrHostOp.WallClock)), Does.Contain("return time.Now().UnixNano()"));
    Assert.That(Value(IrHost.Of(IrHostOp.LocalIsDst, R(_t)), _t), Does.Contain("return time.Unix(0, t).IsDST()"));
    Assert.That(Value(IrHost.Of(IrHostOp.LocalOffset, R(_t)), _t), Does.Contain("return plyLocalOffset(t)").And.Contain("func plyLocalOffset(t int64) int64 {"));
    Assert.That(Value(IrHost.Of(IrHostOp.LocalAbbreviation, R(_t)), _t), Does.Contain("return plyLocalAbbreviation(t)"));
  }

  [Test]
  public void MonotonicClock_CountsFromTheStartOfThePackage() {
    var read = new IrBinary(IrBinaryOp.Subtract, IrHost.Of(IrHostOp.MonotonicClock), IrHost.Of(IrHostOp.MonotonicClock));
    var text = Emit(Returning(IrType.I64, [], read));
    Assert.That(text, Does.Contain("return int64(time.Since(plyStart)) - int64(time.Since(plyStart))"));
    Assert.That(text.Split("var plyStart = time.Now()"), Has.Length.EqualTo(2));
  }

  [TestCase("go1.18", "return plyRandom()", "\"crypto/rand\"")]
  [TestCase("go1.21", "return plyRandom()", "\"crypto/rand\"")]
  [TestCase("go1.22", "return rand.Float64()", "\"math/rand/v2\"")]
  [TestCase("go1.27", "return rand.Float64()", "\"math/rand/v2\"")]
  public void Random_IsThatOfMathRandWhereNoSeedIsFixed(string profile, string expected, string import) {
    var text = Emit(Returning(IrType.F64, [], IrHost.Of(IrHostOp.Random)), profile);
    Assert.That(text, Does.Contain(expected).And.Contain(import));
  }

  [Test]
  public void RandomAndSecureBytes_ImportTheirOwnPackageEach() {
    var module = new IrModule("M", [
      Function("draw", IrType.F64, [], new IrReturn(IrHost.Of(IrHostOp.Random))),
      Function("fill", IrType.Array(IrType.U8), [_n], new IrReturn(IrHost.Of(IrHostOp.SecureRandomBytes, R(_n))))
    ]);
    var files = GoEmitter.Emit(module, GoProfile.Default);
    Assert.That(files.Single(file => file.Path == "polyrt.go").Content, Does.Contain("import \"crypto/rand\"").And.Contain("panic(\"integer overflow\")").And.Not.Contain("math/rand"));
    Assert.That(files.Single(file => file.Path == "m.go").Content, Does.Contain("import \"math/rand/v2\"").And.Contain("return plySecureBytes(n)").And.Not.Contain("crypto/rand"));
  }

  [Test]
  public void TwoDrawsInOneCondition_StayTwo() {
    IrBinary Draw() => new(IrBinaryOp.Less, IrHost.Of(IrHostOp.Random), F64(0.5));
    Assert.That(Body(IrType.Bool, [], new IrBinary(IrBinaryOp.LogicalAnd, Draw(), Draw())), Does.Contain("return rand.Float64() < 0.5 && rand.Float64() < 0.5"));
  }

  [Test]
  public void DroppedValue_IsStillAsked()
    => Assert.That(Statement(IrHost.Of(IrHostOp.Random)), Does.Contain("rand.Float64()"));

  [Test]
  public void Environment_IsAPointerThatMayBeNil() {
    var read = IrHost.Of(IrHostOp.Environment, R(_s));
    Assert.That(Value(read, _s), Does.Contain("func F(s string) *string {\n\treturn plyEnvironment(s)\n}"));
    Assert.That(Body(IrType.Bool, [_s], new IrIsNull(read)), Does.Contain("return plyEnvironment(s) == nil"));
    Assert.That(Body(IrType.I32, [_s], new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [read])), Does.Contain("plyUTF16Len(*plyEnvironment(s))"));
    Assert.That(Value(IrHost.Of(IrHostOp.Environment, new IrNull(IrType.String))), Does.Contain("return plyEnvironmentOf(nil)").And.Contain("func plyEnvironment("));
  }

  [Test]
  public void Process_IsAskedThroughHelpers() {
    Assert.That(Value(IrHost.Of(IrHostOp.Platform)), Does.Contain("return plyPlatform()").And.Contain("runtime.GOOS"));
    Assert.That(Value(IrHost.Of(IrHostOp.Program)), Does.Contain("return plyProgram()").And.Contain("os.Executable()"));
    Assert.That(Value(IrHost.Of(IrHostOp.Arguments)), Does.Contain("func F() *[]string {\n\treturn plyArguments()\n}").And.Contain("os.Args[1:]"));
  }

  [Test]
  public void PackagesOfTheHost_AreNamesNothingTakes() {
    var (time, os) = (L("time", IrType.I32), L("os", IrType.I32));
    var rand = new IrFunction("rand", false, IrType.I32, [], [], new IrBlock([new IrReturn(I(1))]));
    var text = Emit(new IrModule("M", [Function("sum", IrType.I32, [time, os], new IrReturn(Bin(IrBinaryOp.Add, R(time), R(os)))), rand]));
    Assert.That(text, Does.Contain("func Sum(time_, os_ int32) int32 {").And.Contain("return time_ + os_").And.Contain("func rand_() int32 {").And.Not.Contain("import"));
  }

  [TestCase(IrHostOp.Exists, "plyExists(s)")]
  [TestCase(IrHostOp.Size, "plyFileSize(s)")]
  [TestCase(IrHostOp.List, "plyListDirectory(s)")]
  [TestCase(IrHostOp.IsDirectory, "plyIsDirectory(s)")]
  [TestCase(IrHostOp.Modified, "plyModified(s)")]
  [TestCase(IrHostOp.WorkingDirectory, "plyWorkingDirectory()")]
  [TestCase(IrHostOp.Input, "plyInput()")]
  public void WhatAPathTells_IsAHelper(IrHostOp op, string expected) {
    IrLocal[] operands = [.. IrHostOperations.OperandsOf(op).Select(_ => _s)];
    var operation = IrHost.Of(op, [.. operands.Select(R)]);
    Assert.That(Value(operation, operands), Does.Contain($"return {expected}\n"));
    Assert.That(Statement(operation, operands), Does.Contain($"\n\t{expected}\n"), "its value dropped");
  }

  /// <summary>Standard input of a byte per character (#3977) is read by a helper of its own, and that of UTF-8 by the one it always had.</summary>
  [TestCase(IrTextEncoding.Utf8, "plyInput()")]
  [TestCase(IrTextEncoding.Latin1, "plyInputBytes()")]
  [TestCase(IrTextEncoding.Ascii, "plyInput()")]
  public void StandardInput_IsReadInTheEncodingOfTheStreams(IrTextEncoding streams, string expected) {
    var module = new IrModule("M", [Function("f", IrType.Void, [], new IrExprStmt(IrHost.Of(IrHostOp.Input)), new IrReturn(null))]) { StandardStreams = streams };
    Assert.That(Emit(module), Does.Contain($"\n\t{expected}\n"));
  }

  [TestCase(IrHostOp.Remove, "plyRemove(s)")]
  [TestCase(IrHostOp.MakeDirectory, "plyMakeDirectory(s)")]
  [TestCase(IrHostOp.RemoveDirectory, "plyRemoveDirectory(s)")]
  [TestCase(IrHostOp.Rename, "plyRename(s, s)")]
  public void ChangeOfADirectory_IsAHelper(IrHostOp op, string expected)
    => Assert.That(Statement(IrHost.Of(op, [.. IrHostOperations.OperandsOf(op).Select(_ => R(_s))]), _s), Does.Contain($"\n\t{expected}\n"));

  [TestCase(IrHostMode.Read, "os.O_RDONLY")]
  [TestCase(IrHostMode.Write, "os.O_WRONLY|os.O_CREATE|os.O_TRUNC")]
  [TestCase(IrHostMode.Append, "os.O_WRONLY|os.O_CREATE|os.O_APPEND")]
  [TestCase(IrHostMode.Exclusive, "os.O_WRONLY|os.O_CREATE|os.O_EXCL")]
  public void OpenOfAFile_TakesTheFlagsOfOs(IrHostMode mode, string flags) {
    Assert.That(Value(IrHost.Open(R(_s), IrFileOpen.Bytes(mode)), _s), Does.Contain($"func F(s string) *plyBinaryFile {{\n\treturn plyOpenBinary(s, {flags})\n}}"));
    Assert.That(Value(IrHost.Open(R(_s), IrFileOpen.Text(mode)), _s), Does.Contain($"func F(s string) *plyTextFile {{\n\treturn plyOpenText(s, {flags}, \"utf-8\", \"universal\")\n}}"));
  }

  [TestCase(IrTextEncoding.Utf8Sig, IrNewline.Untranslated, "\"utf-8-sig\", \"\"")]
  [TestCase(IrTextEncoding.Latin1, IrNewline.Lf, "\"latin-1\", \"\\n\"")]
  [TestCase(IrTextEncoding.Ascii, IrNewline.Crlf, "\"ascii\", \"\\r\\n\"")]
  [TestCase(IrTextEncoding.Utf16, IrNewline.Cr, "\"utf-16\", \"\\r\"")]
  public void OpenOfText_NamesItsEncodingAndNewline(IrTextEncoding encoding, IrNewline newline, string expected)
    => Assert.That(Value(IrHost.Open(R(_s), IrFileOpen.Text(IrHostMode.Read, encoding, newline)), _s), Does.Contain($"plyOpenText(s, os.O_RDONLY, {expected})"));

  [Test]
  public void UseOfAFile_IsAMethodOfItsType() {
    var (text, binary, data) = (L("t", IrHostFiles.TextFileType), L("b", IrHostFiles.BinaryFileType), L("d", IrHostFiles.Bytes));
    Assert.That(Value(IrHost.Of(IrHostOp.Read, R(text)), text), Does.Contain("func F(t *plyTextFile) string {\n\treturn t.read()\n}"));
    Assert.That(Value(IrHost.Of(IrHostOp.ReadLine, R(binary)), binary), Does.Contain("func F(b *plyBinaryFile) []uint8 {\n\treturn b.readLine()\n}"));
    Assert.That(Statement(IrHost.Of(IrHostOp.WriteFile, R(text), R(_s)), text, _s), Does.Contain("\n\tt.write(s)\n"));
    Assert.That(Statement(IrHost.Of(IrHostOp.WriteFile, R(binary), R(data)), binary, data), Does.Contain("\n\tb.write(d)\n"));
    Assert.That(Statement(IrHost.Of(IrHostOp.Close, R(binary)), binary), Does.Contain("\n\tb.close()\n"));
    Assert.That(Statement(IrHost.Of(IrHostOp.WriteFile, R(binary), new IrNull(IrHostFiles.Bytes)), binary), Does.Match(@"b\.write\(plyNotNil\w+\("), "the nil slice would write nothing");
  }

  [Test]
  public void AVariableNamedAsAPackageOfTheFiles_KeepsItsNameWithoutFiles() {
    var sort = new IrFunction("sort", false, IrType.I32, [], [], new IrBlock([new IrReturn(I(1))]));
    IrModule With(IrStmt first) => new("M", [Function("f", IrType.I32, [_s], first, new IrReturn(new IrCall("sort", IrType.I32, []))), sort]);
    Assert.That(Emit(With(new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, R(_s))))), Does.Contain("func sort() int32 {"));
    var files = Emit(With(new IrExprStmt(IrHost.Of(IrHostOp.List, R(_s)))));
    Assert.That(files, Does.Contain("func sort2() int32 {").And.Contain("import").And.Contain("\"sort\"").And.Contain("\"syscall\""));
  }

  [Test]
  public void AnIoError_WithItsKind_IsAFileError() {
    var (error, e) = (IrType.Object(IrExceptionClass.IoError), L("e", IrType.Object(IrExceptionClass.IoError)));
    var made = new IrNew(error, IrExceptionClass.IoErrorOfKind, [R(_s), R(_n)]);
    var text = Emit(new IrModule("M", [
      Function("make", error, [_s, _n], new IrReturn(made)),
      Function("kind", IrType.I32, [e], new IrReturn(new IrFieldLoad(R(e), IrExceptionClass.Kind))),
      Function("path", IrType.String, [e], new IrReturn(new IrFieldLoad(R(e), IrExceptionClass.Path)))]));
    Assert.That(text, Does.Contain("return error(&plyFileError{kind: n, err: errors.New(s)})").And.Contain("return plyIoKind(plyNotNilError(e))")
      .And.Contain("func Path(e error) *string {\n\treturn plyIoPath(plyNotNilError(e))\n}"));
  }

  [Test]
  public void EveryOtherOperation_IsWritten() {
    // A digest (#2993) is refused by Go, as HostDigestBackendTests checks.
    foreach (var op in Enum.GetValues<IrHostOp>().Where(op => !IrHostOperations.IsFile(op) && !IrHostDigests.IsDigest(op))) {
      var operands = IrHostOperations.OperandsOf(op).Select(type => type.IsString ? (IrExpr)new IrStrConst("p") : C(type, 1));
      var module = new IrModule("M", [Function("f", IrType.Void, [], new IrExprStmt(IrHost.Of(op, [.. operands])), new IrReturn(null))]);
      Assert.That(Problems(module), Is.Empty, op.ToString());
    }
  }

}
