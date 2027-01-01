using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The host files in the IR (#1760, ADR 0010): every scenario of <c>tests/fixtures/ir/host/files.json</c>
/// run by the interpreter against a fixed host gives what CPython gave, on a host of each line
/// separator; the text codec, the fixed host's directory, the verifier and the module format.
/// </summary>
[TestFixture]
public sealed class HostFilesTests {

  private static IEnumerable<string> Scenarios => HostFilesScenarios.Names;

  [TestCaseSource(nameof(Scenarios))]
  public void AScenario_OnLinux_IsWhatCPythonDid(string name)
    => Assert.That(HostFilesScenarios.Interpret(HostFilesScenarios.Module(name), "linux"), Is.EqualTo(HostFilesScenarios.Expected(name, "linux")));

  [TestCaseSource(nameof(Scenarios))]
  public void AScenario_OnWindows_IsWhatCPythonDid(string name)
    => Assert.That(HostFilesScenarios.Interpret(HostFilesScenarios.Module(name), "windows"), Is.EqualTo(HostFilesScenarios.Expected(name, "windows")));

  [Test]
  public void TheScenarios_AreThoseOfTheFixture()
    => Assert.That(Scenarios.ToList(), Has.Member("write-universal").And.Member("errors").And.Member("misuse").And.Member("directories").And.Member("directory-errors").And.Count.EqualTo(19));

  // The fixed host's directory.

  private static readonly Dictionary<string, string> _none = [];

  [Test]
  public void AFixedHost_DeniesAPath() {
    var host = new FixedHost([], _none);
    host.Deny("secret.txt");
    Assert.That(() => host.Open("secret.txt", IrHostMode.Write), Throws.TypeOf<IrIoException>().With.Property("Kind").EqualTo(IrIoErrorKind.PermissionDenied).And.Message.EqualTo("Permission denied"));
    Assert.That(() => host.Remove("secret.txt"), Throws.TypeOf<IrIoException>().With.Property("Path").EqualTo("secret.txt"));
  }

  [Test]
  public void AFixedHost_OpensInADirectoryItWasGiven() {
    var host = new FixedHost([], _none);
    host.AddDirectory("d");
    var file = host.Open("d/t.bin", IrHostMode.Exclusive);
    file.Write([1, 2]);
    file.Close();
    Assert.That((host.Exists("d"), host.Exists("d/t.bin"), host.Files["d/t.bin"]), Is.EqualTo((true, true, new byte[] { 1, 2 })));
  }

  [Test]
  public void AFixedHost_ListsADirectoryItWasGiven_AndDeniesOne() {
    var host = new FixedHost([], _none);
    host.AddDirectory("d");
    host.AddDirectory("d/b");
    host.Open("d/a.txt", IrHostMode.Write).Write([1, 2, 3]);
    host.Open("d/b/c.txt", IrHostMode.Write).Close();
    Assert.That((host.List("."), host.List("d"), host.Size("d/a.txt")), Is.EqualTo((new[] { "d" }, new[] { "a.txt", "b" }, 3L)));
    host.Deny("d/x");
    Assert.That(() => host.MakeDirectory("d/x"), Throws.TypeOf<IrIoException>().With.Property("Kind").EqualTo(IrIoErrorKind.PermissionDenied));
    host.Deny("d/b/c");
    host.AddDirectory("d/b/c");
    Assert.That(() => host.RemoveDirectory("d/b/c"), Throws.TypeOf<IrIoException>().With.Property("Kind").EqualTo(IrIoErrorKind.PermissionDenied));
    Assert.That(() => host.RemoveDirectory("d/b"), Throws.TypeOf<IrIoException>().With.Property("Kind").EqualTo(IrIoErrorKind.DirectoryNotEmpty).And.Message.EqualTo("Directory not empty"));
  }

  [Test]
  public void AFixedHost_ReadsWhatIsLeft() {
    var host = new FixedHost([], _none);
    host.Open("t.bin", IrHostMode.Write).Write([7]);
    var file = host.Open("t.bin", IrHostMode.Read);
    Assert.That((file.WasEmpty, file.Read(), file.Read()), Is.EqualTo((false, new byte[] { 7 }, Array.Empty<byte>())));
  }

  // The root and the folders above the working directory (#3801).

  private static IrIoErrorKind? Kind(Action action) {
    try {
      action();
      return null;
    } catch (IrIoException exception) {
      return exception.Kind;
    }
  }

  [TestCase("/", true)]
  [TestCase("/home", true)]
  [TestCase("/home/me", true)]
  [TestCase("/home/me/work", true)]
  [TestCase("/hom", false)]
  [TestCase("/home/m", false)]
  [TestCase("/other", false)]
  [TestCase("/home/me/work/sub", false)]
  [TestCase("home", false)]
  public void TheFoldersAboveTheWorkingDirectory_Exist(string path, bool exists) {
    var host = new FixedHost([], _none) { WorkingDirectory = "/home/me/work" };
    Assert.That((host.Exists(path), host.IsDirectory(path)), Is.EqualTo((exists, exists)));
  }

  [Test]
  public void AFolderAboveTheWorkingDirectory_ListsTheWayToIt() {
    var host = new FixedHost([], _none) { WorkingDirectory = "/home/me" };
    host.AddDirectory("sub");
    Assert.That((host.List("/"), host.List("/home"), host.List("/home/me")), Is.EqualTo((new[] { "home" }, new[] { "me" }, new[] { "sub" })));
    host.AddDirectory("/tmp");
    host.AddDirectory("/home");
    Assert.That((host.List("/"), host.List("/home")), Is.EqualTo((new[] { "home", "tmp" }, new[] { "me" })));
  }

  [Test]
  public void AWorkingDirectoryAtTheRoot_HasNothingAboveIt() {
    var host = new FixedHost([], _none) { WorkingDirectory = "/" };
    Assert.That((host.IsDirectory("/"), host.IsDirectory(".")), Is.EqualTo((true, true)));
  }

  [Test]
  public void NothingIsMade_DirectlyAboveTheWorkingDirectory() {
    var host = new FixedHost([], _none) { WorkingDirectory = "/home/me" };
    host.Open("t.txt", IrHostMode.Write).Close();
    host.AddDirectory("d");
    Assert.Multiple(() => {
      Assert.That(Kind(() => host.MakeDirectory("/")), Is.EqualTo(IrIoErrorKind.AlreadyExists));
      Assert.That(Kind(() => host.MakeDirectory("/home")), Is.EqualTo(IrIoErrorKind.AlreadyExists));
      Assert.That(Kind(() => host.MakeDirectory("/x")), Is.EqualTo(IrIoErrorKind.PermissionDenied));
      Assert.That(Kind(() => host.MakeDirectory("/home/x")), Is.EqualTo(IrIoErrorKind.PermissionDenied));
      Assert.That(Kind(() => host.MakeDirectory("/x/y")), Is.EqualTo(IrIoErrorKind.NotFound));
      Assert.That(Kind(() => host.Open("/x", IrHostMode.Write)), Is.EqualTo(IrIoErrorKind.PermissionDenied));
      Assert.That(Kind(() => host.Open("/x", IrHostMode.Exclusive)), Is.EqualTo(IrIoErrorKind.PermissionDenied));
      Assert.That(Kind(() => host.Open("/x", IrHostMode.Read)), Is.EqualTo(IrIoErrorKind.NotFound));
      Assert.That(Kind(() => host.Open("/", IrHostMode.Read)), Is.EqualTo(IrIoErrorKind.IsADirectory));
      Assert.That(Kind(() => host.Rename("t.txt", "/x")), Is.EqualTo(IrIoErrorKind.PermissionDenied));
      Assert.That(Kind(() => host.Rename("t.txt", "/")), Is.EqualTo(IrIoErrorKind.IsADirectory));
      Assert.That(Kind(() => host.Rename("d", "/home")), Is.EqualTo(IrIoErrorKind.DirectoryNotEmpty));
    });
    Assert.That((host.Exists("t.txt"), host.Exists("d")), Is.EqualTo((true, true)), "a refused move leaves the entry where it was");
  }

  [Test]
  public void TheFoldersAboveTheWorkingDirectory_AreNeitherRemovedNorMoved() {
    var host = new FixedHost([], _none);
    Assert.Multiple(() => {
      Assert.That(Kind(() => host.RemoveDirectory("/")), Is.EqualTo(IrIoErrorKind.DirectoryNotEmpty));
      Assert.That(Kind(() => host.Remove("/")), Is.EqualTo(IrIoErrorKind.IsADirectory));
      Assert.That(Kind(() => host.Rename("/", "x")), Is.EqualTo(IrIoErrorKind.PermissionDenied));
    });
  }

  [Test]
  public void ADirectoryATestAddsOutside_IsWritable() {
    var host = new FixedHost([], _none);
    host.AddDirectory("/tmp");
    host.MakeDirectory("/tmp/a");
    host.Open("/tmp/a/t", IrHostMode.Write).Close();
    Assert.That((host.List("/tmp"), host.List("/tmp/a")), Is.EqualTo((new[] { "a" }, new[] { "t" })));
  }

  // The text codec.

  [TestCase(IrTextEncoding.Utf8, "41", "A")]
  [TestCase(IrTextEncoding.Utf8Sig, "efbbbf41", "A")]
  [TestCase(IrTextEncoding.Utf8Sig, "efbb", null)]
  [TestCase(IrTextEncoding.Utf16, "fffe4100", "A")]
  [TestCase(IrTextEncoding.Utf16, "feff0041", "A")]
  [TestCase(IrTextEncoding.Utf16, "4100", null)]
  [TestCase(IrTextEncoding.Utf16, "", "")]
  [TestCase(IrTextEncoding.Utf16, "ff", null)]
  [TestCase(IrTextEncoding.Latin1, "ff", "ÿ")]
  [TestCase(IrTextEncoding.Ascii, "7f", "\u007f")]
  [TestCase(IrTextEncoding.Ascii, "80", null)]
  public void Decode_IsWhatCPythonDecodes(IrTextEncoding encoding, string hex, string? text) {
    var bytes = Convert.FromHexString(hex);
    if (text is null)
      Assert.That(() => IrFileText.Decode(bytes, encoding), Throws.TypeOf<IrIoException>().With.Property("Kind").EqualTo(IrIoErrorKind.InvalidData));
    else
      Assert.That(IrFileText.Decode(bytes, encoding), Is.EqualTo(text));
  }

  [TestCase(IrTextEncoding.Utf8Sig, true, "efbbbf41")]
  [TestCase(IrTextEncoding.Utf8Sig, false, "41")]
  [TestCase(IrTextEncoding.Utf8, true, "41")]
  [TestCase(IrTextEncoding.Utf16, true, "fffe4100")]
  [TestCase(IrTextEncoding.Utf16, false, "4100")]
  [TestCase(IrTextEncoding.Latin1, true, "41")]
  public void Encode_WritesTheMarkOnlyAtTheStart(IrTextEncoding encoding, bool atStart, string hex)
    => Assert.That(Convert.ToHexStringLower(IrFileText.Encode("A", encoding, atStart)), Is.EqualTo(hex));

  // The code unit is given as a number: an attribute's string would not keep a lone surrogate.
  [TestCase(IrTextEncoding.Latin1, 0x100)]
  [TestCase(IrTextEncoding.Ascii, 0x80)]
  [TestCase(IrTextEncoding.Utf8, 0xD800)]
  [TestCase(IrTextEncoding.Utf16, 0xDC00)]
  public void Encode_ACodePointBeyondTheEncoding_IsInvalidData(IrTextEncoding encoding, int unit)
    => Assert.That(() => IrFileText.Encode("a" + (char)unit, encoding, false), Throws.TypeOf<IrIoException>().With.Property("Kind").EqualTo(IrIoErrorKind.InvalidData).And.Property("Path").Null);

  [TestCase(IrNewline.Universal, "a\nb\nc\nd\n\ne", 0, 2)]
  [TestCase(IrNewline.Untranslated, "a\r\nb", 0, 3)]
  [TestCase(IrNewline.Untranslated, "a\rb", 0, 2)]
  [TestCase(IrNewline.Untranslated, "a\r", 0, 2)]
  [TestCase(IrNewline.Lf, "a\rb\n", 0, 4)]
  [TestCase(IrNewline.Crlf, "a\nb\r\n", 0, 5)]
  [TestCase(IrNewline.Crlf, "a\r", 0, 2)]
  [TestCase(IrNewline.Cr, "a\nb\r", 0, 4)]
  [TestCase(IrNewline.Cr, "", 0, 0)]
  public void ALine_EndsAfterItsTerminator(IrNewline newline, string text, int start, int end)
    => Assert.That(IrFileText.LineEnd(text, start, newline), Is.EqualTo(end));

  [Test]
  public void ALineOfBytes_EndsAfterItsFeed() {
    byte[] bytes = [0, 10, 13, 13];
    Assert.That((IrFileText.LineEnd(bytes, 0), IrFileText.LineEnd(bytes, 2)), Is.EqualTo((2, 4)));
  }

  [TestCase(IrNewline.Universal, "\r\n", "a\r\nb")]
  [TestCase(IrNewline.Universal, "\n", "a\nb")]
  [TestCase(IrNewline.Untranslated, "\r\n", "a\nb")]
  [TestCase(IrNewline.Lf, "\r\n", "a\nb")]
  [TestCase(IrNewline.Crlf, "\n", "a\r\nb")]
  [TestCase(IrNewline.Cr, "\n", "a\rb")]
  public void AWrite_TranslatesItsFeeds(IrNewline newline, string separator, string written)
    => Assert.That(IrFileText.Written("a\nb", newline, separator), Is.EqualTo(written));

  [TestCase(IrTextEncoding.Utf8, "utf-8")]
  [TestCase(IrTextEncoding.Utf8Sig, "utf-8-sig")]
  [TestCase(IrTextEncoding.Latin1, "latin-1")]
  [TestCase(IrTextEncoding.Ascii, "ascii")]
  [TestCase(IrTextEncoding.Utf16, "utf-16")]
  public void AnEncoding_IsNamedAsPythonNamesIt(IrTextEncoding encoding, string name) => Assert.That(IrHostFiles.Name(encoding), Is.EqualTo(name));

  // The interpreter.

  private static IrStrConst S(string text) => new(text);

  private static IrModule Run(IrLocal[] locals, params IrStmt[] body)
    => new("HostFiles", [new IrFunction("Run", true, IrType.Void, [], locals, new IrBlock([.. body, new IrReturn(null)]))]);

  private static IrModule Returning(IrType type, IrExpr value)
    => new("HostFiles", [new IrFunction("Run", true, type, [], [], new IrBlock([new IrReturn(value)]))]);

  [Test]
  public void TheScenarioOfTheIssue_WritesTheSeparatorOfTheHost() {
    var file = new IrLocal("file", IrHostFiles.TextFileType);
    var module = Run([file],
      new IrDeclare(file, IrHost.Open(S("t.txt"), IrFileOpen.Text(IrHostMode.Write))),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteFile, new IrLocalRef(file), S("a\nb\n"))),
      new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrLocalRef(file))),
      new IrAssign(file, IrHost.Open(S("t.txt"), IrFileOpen.Text(IrHostMode.Read))),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, IrHost.Of(IrHostOp.Read, new IrLocalRef(file)))));
    var host = new FixedHost([], _none, "windows");
    IrInterpreter.InstantiateHosted(module, host).Call("Run", []);
    Assert.That((host.Files["t.txt"], host.Output), Is.EqualTo(("a\r\nb\r\n"u8.ToArray(), "a\nb\n")));
  }

  [Test]
  public void AMissingFile_IsAnIoErrorOfItsKindAndPath() {
    var host = new FixedHost([], _none);
    var thrown = Assert.Throws<IrException>(() => IrInterpreter.InstantiateHosted(Returning(IrHostFiles.TextFileType, IrHost.Open(S("missing.txt"), IrFileOpen.Text(IrHostMode.Read))), host).Call("Run", []))!;
    Assert.That((thrown.Class, thrown.Message), Is.EqualTo((IrExceptionClass.IoError, "No such file or directory")));
  }

  [Test]
  public void AnOperationOnANullFile_TrapsAsANullReference()
    => Assert.That(() => IrInterpreter.InstantiateHosted(Run([], new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrNull(IrHostFiles.TextFileType)))), new FixedHost([], _none)).Call("Run", []),
      Throws.TypeOf<IrTrapException>().With.Property("Trap").EqualTo(IrTrap.NullReference));

  [Test]
  public void AFileOperation_WithoutAHost_FailsWithTheStableMessage()
    => Assert.That(() => IrInterpreter.Call(Returning(IrType.Bool, IrHost.Of(IrHostOp.Exists, S("."))), "Run", []), Throws.InvalidOperationException.With.Message.EqualTo(IrInterpreter.NoHost));

  [TestCase(IrTrap.FileClosed, "file closed")]
  [TestCase(IrTrap.UnsupportedOperation, "unsupported operation")]
  public void TheTrapsOfFiles_HaveTheirMessagesAndClasses(IrTrap trap, string message) {
    var exception = new IrTrapException(trap);
    Assert.That((exception.Message, exception.Class), Is.EqualTo((message, trap == IrTrap.FileClosed ? IrExceptionClass.InvalidOperationException : IrExceptionClass.NotSupportedException)));
  }

  [Test]
  public void AnIoErrorMadeByAModule_HasTheKindOtherAndNoPath() {
    var error = new IrLocal("error", IrType.Object(IrExceptionClass.IoError));
    var module = new IrModule("HostFiles", [new IrFunction("Run", true, IrType.String, [], [error], new IrBlock([
      new IrDeclare(error, new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.Constructor(IrExceptionClass.IoError, 1), [S("m")])),
      new IrReturn(new IrConditional(new IrIsNull(new IrFieldLoad(new IrLocalRef(error), IrExceptionClass.Path)),
        new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrFieldLoad(new IrLocalRef(error), IrExceptionClass.Kind)]), S("path")))
    ]))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "Run", []), Is.EqualTo("0"));
  }

  // The verifier.

  private static IReadOnlyList<string> Problems(IrExpr expression) => [.. IrVerifier.Verify(Run([], new IrExprStmt(expression))).Select(diagnostic => diagnostic.Message)];

  private static readonly IrNull _text = new(IrHostFiles.TextFileType);

  private static readonly IrNull _binary = new(IrHostFiles.BinaryFileType);

  private static readonly IrExpr _bytes = new IrNull(IrHostFiles.Bytes);

  [Test]
  public void TheVerifier_RefusesATextWriteOfBytes() => Assert.That(Problems(IrHost.Of(IrHostOp.WriteFile, _text, _bytes)), Has.Some.Contains("a text write of a u8[]"));

  [Test]
  public void TheVerifier_RefusesABinaryWriteOfAString() => Assert.That(Problems(IrHost.Of(IrHostOp.WriteFile, _binary, S("x"))), Has.Some.Contains("a binary write of a str"));

  [Test]
  public void TheVerifier_RefusesAWriteToAString() => Assert.That(Problems(IrHost.Of(IrHostOp.WriteFile, S("f"), S("x"))), Has.Some.Contains("HostWrite of a str, expected a TextFile"));

  [Test]
  public void TheVerifier_RefusesAnEncodingOfABinaryFile()
    => Assert.That(Problems(IrHost.Open(S("t"), IrFileOpen.Bytes(IrHostMode.Read) with { Encoding = IrTextEncoding.Utf8 })), Has.Some.Contains("HostOpen of a binary file with an encoding or a newline handling"));

  [Test]
  public void TheVerifier_RefusesANewlineHandlingOfABinaryFile()
    => Assert.That(Problems(IrHost.Open(S("t"), IrFileOpen.Bytes(IrHostMode.Read) with { Newline = IrNewline.Lf })), Has.Some.Contains("HostOpen of a binary file"));

  [Test]
  public void TheVerifier_RefusesATextFileWithoutAnEncoding()
    => Assert.That(Problems(IrHost.Open(S("t"), IrFileOpen.Text(IrHostMode.Read) with { Encoding = null })), Has.Some.Contains("HostOpen of a text file without an encoding or a newline handling"));

  [Test]
  public void TheVerifier_RefusesATextFileWithoutANewlineHandling()
    => Assert.That(Problems(IrHost.Open(S("t"), IrFileOpen.Text(IrHostMode.Read) with { Newline = null })), Has.Some.Contains("HostOpen of a text file without"));

  [Test]
  public void TheVerifier_RefusesAnOpenWithoutAMode() => Assert.That(Problems(new IrHost(IrHostOp.Open, IrHostFiles.TextFileType, [S("t")])), Has.Some.Contains("HostOpen without a mode"));

  [Test]
  public void TheVerifier_RefusesAModeOfAnotherOperation()
    => Assert.That(Problems(IrHost.Of(IrHostOp.Exists, S("t")) with { File = IrFileOpen.Text(IrHostMode.Read) }), Has.Some.Contains("HostExists with a mode, which only HostOpen has"));

  [Test]
  public void TheVerifier_RefusesAnOpenOfTheWrongType()
    => Assert.That(Problems(IrHost.Open(S("t"), IrFileOpen.Bytes(IrHostMode.Read)) with { Type = IrHostFiles.TextFileType }), Has.Some.Contains("HostOpen has the type TextFile, expected BinaryFile"));

  [Test]
  public void TheVerifier_RefusesAReadOfTheWrongType()
    => Assert.That(Problems(new IrHost(IrHostOp.Read, IrType.String, [_binary])), Has.Some.Contains("HostRead has the type str, expected u8[]"));

  [Test]
  public void TheVerifier_RefusesACloseWithoutAFile() => Assert.That(Problems(new IrHost(IrHostOp.Close, IrType.Void, [])), Has.Some.Contains("HostClose takes 1 operands, not 0"));

  [Test]
  public void TheVerifier_AcceptsEveryOperationOfBothKindsOfFile() {
    IrExpr[] operations = [
      IrHost.Open(S("t"), IrFileOpen.Text(IrHostMode.Append, IrTextEncoding.Utf16, IrNewline.Cr)), IrHost.Open(S("t"), IrFileOpen.Bytes(IrHostMode.Exclusive)),
      IrHost.Of(IrHostOp.Read, _text), IrHost.Of(IrHostOp.ReadLine, _binary), IrHost.Of(IrHostOp.WriteFile, _text, S("x")), IrHost.Of(IrHostOp.WriteFile, _binary, _bytes),
      IrHost.Of(IrHostOp.Close, _binary), IrHost.Of(IrHostOp.Exists, S("t")), IrHost.Of(IrHostOp.Remove, S("t")),
      IrHost.Of(IrHostOp.MakeDirectory, S("d")), IrHost.Of(IrHostOp.RemoveDirectory, S("d")), IrHost.Of(IrHostOp.List, S("d")), IrHost.Of(IrHostOp.Size, S("t"))
    ];
    Assert.That(operations.SelectMany(Problems), Is.Empty);
  }

  [TestCase(IrHostOp.Read, "str")]
  [TestCase(IrHostOp.Open, "TextFile")]
  [TestCase(IrHostOp.Exists, "bool")]
  [TestCase(IrHostOp.Remove, "void")]
  [TestCase(IrHostOp.MakeDirectory, "void")]
  [TestCase(IrHostOp.RemoveDirectory, "void")]
  [TestCase(IrHostOp.List, "list<str>")]
  [TestCase(IrHostOp.Size, "f64")]
  public void AnOperation_HasItsTypeWithoutOperands(IrHostOp op, string type) => Assert.That(IrHostOperations.TypeOf(op).ToString(), Is.EqualTo(type));

  [TestCase(IrHostOp.Open, true)]
  [TestCase(IrHostOp.Remove, true)]
  [TestCase(IrHostOp.List, true)]
  [TestCase(IrHostOp.Size, true)]
  [TestCase(IrHostOp.Platform, false)]
  public void AnOperation_IsOneOfTheFilesOrOfTheProcess(IrHostOp op, bool file) => Assert.That(IrHostOperations.IsFile(op), Is.EqualTo(file));

  [TestCase(IrHostOp.WriteFile, "HostWrite")]
  [TestCase(IrHostOp.ReadLine, "HostReadLine")]
  [TestCase(IrHostOp.MakeDirectory, "HostMakeDirectory")]
  public void AFileOperation_IsNamedAsTheADRNamesIt(IrHostOp op, string name) => Assert.That(IrHostOperations.Name(op), Is.EqualTo(name));

  [Test]
  public void AFileOperation_IsRefusedForWantOfAFileSystem()
    => Assert.That(IrHostOperations.Refusal(IrHostOp.Open, "es2022"), Is.EqualTo("host operation 'HostOpen' cannot be expressed in profile 'es2022': it has no file system"));

  [Test]
  public void TheFileTypes_AreTheirClasses() {
    Assert.That((IrHostFiles.IsFile(IrHostFiles.TextFileType), IrHostFiles.IsFile(IrHostFiles.BinaryFileType), IrHostFiles.IsFile(IrType.String)), Is.EqualTo((true, true, false)));
    Assert.That((IrHostFiles.ContentOf(IrHostFiles.BinaryFileType), IrHostFiles.ContentOf(IrHostFiles.TextFileType)), Is.EqualTo((IrHostFiles.Bytes, IrType.String)));
  }

  // The module format.

  [TestCaseSource(nameof(Scenarios))]
  public void TheModuleFormat_KeepsEveryScenario(string name) {
    var module = HostFilesScenarios.Module(name);
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(HostFilesScenarios.Interpret(read, "linux"), Is.EqualTo(HostFilesScenarios.Interpret(module, "linux")));
    Assert.That(IrTree.Nodes(read.Functions[^1].Body).OfType<IrHost>().Select(operation => (operation.Op, operation.File)),
      Is.EqualTo(IrTree.Nodes(module.Functions[^1].Body).OfType<IrHost>().Select(operation => (operation.Op, operation.File))));
  }

}
