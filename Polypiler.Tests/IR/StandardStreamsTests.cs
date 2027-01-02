using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The encoding of a module's standard streams (ADR 0010, amendment of #3977): UTF-8 unless the module asks
/// for a byte per character, kept by the module format and named by the printed IR, written by the C#
/// backend byte by byte, and refused by name by a backend that does not write it.
/// </summary>
[TestFixture]
public sealed class StandardStreamsTests {

  private static IrStmt Host(IrHostOp op, params IrExpr[] arguments) => new IrExprStmt(IrHost.Of(op, arguments));

  private static IrModule Module(IrTextEncoding streams, params IrStmt[] statements)
    => new IrModule("Streams", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock(statements))]) { StandardStreams = streams };

  private static IrModule Printing(IrTextEncoding streams, string text = "\u00C9")
    => Module(streams, Host(IrHostOp.WriteOutput, new IrStrConst(text)));

  [Test]
  public void AModule_WritesItsStreamsInUtf8_UnlessItSaysOtherwise()
    => Assert.That(new IrModule("M", []).StandardStreams, Is.EqualTo(IrTextEncoding.Utf8));

  /// <summary>Happy path and boundary: a byte per character survives the module format, and UTF-8 adds no byte to it.</summary>
  [TestCase(IrTextEncoding.Latin1)]
  [TestCase(IrTextEncoding.Ascii)]
  [TestCase(IrTextEncoding.Utf8)]
  public void TheModuleFormat_KeepsTheEncoding(IrTextEncoding streams) {
    var bytes = IrModuleFormat.Write(Printing(streams));
    Assert.That(IrModuleFormat.Read(bytes).StandardStreams, Is.EqualTo(streams));
    Assert.That(bytes.Length - IrModuleFormat.Write(Printing(IrTextEncoding.Utf8)).Length, Is.EqualTo(streams == IrTextEncoding.Utf8 ? 0 : 2));
  }

  [Test]
  public void ThePrintedIr_NamesAnEncodingOtherThanUtf8() {
    Assert.That(IrPrinter.Print(Printing(IrTextEncoding.Latin1)), Does.Contain("\nstreams Latin1\n"));
    Assert.That(IrPrinter.Print(Printing(IrTextEncoding.Utf8)), Does.Not.Contain("streams"));
  }

  /// <summary>Each standard stream is a use: output, error and input.</summary>
  [TestCase(IrHostOp.WriteOutput)]
  [TestCase(IrHostOp.WriteError)]
  [TestCase(IrHostOp.Input)]
  public void AStandardStream_IsAUse(IrHostOp op) {
    var module = Module(IrTextEncoding.Latin1, op == IrHostOp.Input ? Host(op) : Host(op, new IrStrConst("x")));
    Assert.That(IrStandardStreams.Uses(module), Is.True);
    Assert.That(IrStandardStreams.Refusals(module, "go", [IrTextEncoding.Utf8]).Select(refusal => (refusal.Code, refusal.Message)),
      Is.EqualTo(new[] { ("PLY0104", "standard streams of a byte per character (latin1) cannot be written by the go backend") }));
  }

  /// <summary>Equivalence classes without a refusal: UTF-8 streams, a backend that writes the encoding, and a module that uses no standard stream.</summary>
  [Test]
  public void NoRefusal_WhereTheBackendWritesTheEncoding_OrNothingUsesTheStreams() {
    Assert.That(IrStandardStreams.Refusals(Printing(IrTextEncoding.Utf8), "go", [IrTextEncoding.Utf8]), Is.Empty);
    Assert.That(IrStandardStreams.Refusals(Printing(IrTextEncoding.Latin1), "csharp", [IrTextEncoding.Utf8, IrTextEncoding.Latin1]), Is.Empty);
    var silent = Module(IrTextEncoding.Latin1, Host(IrHostOp.Exit, new IrConst(IrType.I32, 0)));
    Assert.That(IrStandardStreams.Uses(silent), Is.False);
    Assert.That(IrStandardStreams.Refusals(silent, "go", [IrTextEncoding.Utf8]), Is.Empty);
  }

  [Test]
  public void AnotherEncoding_IsNamedAsItIs()
    => Assert.That(IrStandardStreams.Refusals(Printing(IrTextEncoding.Ascii), "csharp", [IrTextEncoding.Utf8, IrTextEncoding.Latin1]).Single().Message,
      Is.EqualTo("standard streams of ascii cannot be written by the csharp backend"));

  [Test]
  public void TheArguments_AreRequired() {
    Assert.That(() => IrStandardStreams.Uses(null!), Throws.ArgumentNullException);
    Assert.That(() => IrStandardStreams.Refusals(Printing(IrTextEncoding.Latin1), "go", null!), Throws.ArgumentNullException);
  }

  /// <summary>Error path: a backend that writes no standard stream refuses them by name, and writes nothing.</summary>
  [TestCase("powerbasic")]
  [TestCase("kotlin")]
  [TestCase("vbscript")]
  [TestCase("batch")]
  public void TheCommand_RefusesTheStreams_WhereTheBackendDoesNotWriteThem(string backend) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      var options = new Dictionary<string, string> { ["--to"] = backend, ["--output"] = directory };
      Assert.That(TranslateCommand.Emit(Printing(IrTextEncoding.Latin1), options, output, error), Is.EqualTo(TranslateCommand.UnsupportedConstruct));
      Assert.That((output.ToString(), error.ToString().TrimEnd()),
        Is.EqualTo(("", $"polypiler: error PLY0104: standard streams of a byte per character (latin1) cannot be written by the {backend} backend")));
      Assert.That(Directory.Exists(directory), Is.False);
    } finally {
      if (Directory.Exists(directory))
        Directory.Delete(directory, true);
    }
  }

  [TestCase("csharp", null)]
  [TestCase("javascript", null)]
  [TestCase("python", null)]
  [TestCase("perl", null)]
  [TestCase("cpp", null)]
  [TestCase("go", null)]
  [TestCase("rust", null)]
  [TestCase("jvm", null)]
  [TestCase("visualbasic", "vbnet/vb16.9")]
  public void TheCommand_WritesTheStreams_WhereTheBackendWritesThem(string backend, string? profile) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      var options = new Dictionary<string, string> { ["--to"] = backend, ["--output"] = directory };
      if (profile is not null)
        options["--profile"] = profile;

      Assert.That(TranslateCommand.Emit(Printing(IrTextEncoding.Latin1), options, output, error), Is.Zero, error.ToString());
    } finally {
      if (Directory.Exists(directory))
        Directory.Delete(directory, true);
    }
  }

  /// <summary>The C# of a byte per character writes the bytes itself and throws the error of the files on a character above 255; UTF-8 stays as it was.</summary>
  [Test]
  public void CSharp_WritesAByteForACharacter() {
    var bytes = CSharpEmitter.Emit(Printing(IrTextEncoding.Latin1), CSharpProfile.Net100).Single().Content;
    Assert.That(bytes, Does.Contain("stream.Write(narrow, 0, narrow.Length);").And.Contain("class IoError").And.Not.Contain("UTF8Encoding"));
    var text = CSharpEmitter.Emit(Printing(IrTextEncoding.Utf8), CSharpProfile.Net100).Single().Content;
    Assert.That(text, Does.Contain("new global::System.Text.UTF8Encoding(false)").And.Not.Contain("class IoError"));
  }

  [Test]
  public void CSharp_ReadsStandardInputAByteForACharacter() {
    Assert.That(CSharpEmitter.Emit(Module(IrTextEncoding.Latin1, Host(IrHostOp.Input)), CSharpProfile.Net100).Single().Content,
      Does.Contain($"OpenStandardInput(), true, {(int)IrTextEncoding.Latin1}, 1, true)"));
    Assert.That(CSharpEmitter.Emit(Module(IrTextEncoding.Utf8, Host(IrHostOp.Input)), CSharpProfile.Net100).Single().Content,
      Does.Contain("OpenStandardInput(), true, 0, 1, true)"));
  }

  private static FixedHost Interpret(IrModule module, byte[]? input = null) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>()) { StandardInputBytes = input };
    IrInterpreter.InstantiateHosted(module, host).Call("Run", []);
    return host;
  }

  /// <summary>Happy path (#3997): the interpreter writes the bytes of a byte per character to standard output and standard error, as the C# program does.</summary>
  [Test]
  public void Interpreter_WritesAByteForACharacter() {
    var host = Interpret(Module(IrTextEncoding.Latin1, Host(IrHostOp.WriteOutput, new IrStrConst("\u00C9\u00CD\n")), Host(IrHostOp.WriteError, new IrStrConst("\u00BB"))));
    Assert.That((host.OutputBytes, host.ErrorBytes), Is.EqualTo((new byte[] { 0xC9, 0xCD, 0x0A }, new byte[] { 0xBB })));
    Assert.That(host.Output, Is.EqualTo("\u00C9\u00CD\n"));
  }

  /// <summary>Boundary: 255 is the last character of a byte; 256 writes nothing and is the error of invalid data.</summary>
  [Test]
  public void Interpreter_ACharacterAbove255_IsAnIoError() {
    Assert.That(Interpret(Printing(IrTextEncoding.Latin1, "\u00FF")).OutputBytes, Is.EqualTo(new byte[] { 0xFF }));
    var host = new FixedHost([], new Dictionary<string, string>());
    Assert.That(() => IrInterpreter.InstantiateHosted(Printing(IrTextEncoding.Latin1, "A\u0100"), host).Call("Run", []),
      Throws.InstanceOf<IrException>().With.Message.Contains("codec can't encode character '\\u0100' in position 1"));
    Assert.That(host.OutputBytes, Is.Empty);
  }

  /// <summary>Equivalence class: UTF-8 streams write as they always did.</summary>
  [Test]
  public void Interpreter_Utf8Streams_WriteUtf8()
    => Assert.That(Interpret(Printing(IrTextEncoding.Utf8)).OutputBytes, Is.EqualTo(new byte[] { 0xC3, 0x89 }));

  /// <summary>Standard input of a byte per character reads a character for a byte; of UTF-8 it decodes the bytes.</summary>
  [TestCase(IrTextEncoding.Latin1, new byte[] { 0xC9, 0xCD, 0x0A }, "\u00C9\u00CD\n")]
  [TestCase(IrTextEncoding.Utf8, new byte[] { 0xC3, 0x89, 0x0A }, "\u00C9\n")]
  public void Interpreter_ReadsStandardInputInTheModulesEncoding(IrTextEncoding streams, byte[] input, string expected)
    => Assert.That(Interpret(Module(streams, Host(IrHostOp.WriteOutput, IrHost.Of(IrHostOp.ReadLine, IrHost.Of(IrHostOp.Input)))), input).Output, Is.EqualTo(expected));

  /// <summary>The text of a test's standard input stands where it gives no bytes, as UTF-8.</summary>
  [Test]
  public void FixedHost_TakesTheTextOfStandardInput_WithoutBytes() {
    var host = new FixedHost([], new Dictionary<string, string>()) { StandardInput = "\u00C9\n" };
    IrInterpreter.InstantiateHosted(Module(IrTextEncoding.Utf8, Host(IrHostOp.WriteOutput, IrHost.Of(IrHostOp.ReadLine, IrHost.Of(IrHostOp.Input)))), host).Call("Run", []);
    Assert.That(host.Output, Is.EqualTo("\u00C9\n"));
  }

  /// <summary>
  /// The program writes <c>C9 CD 0A</c> to standard output and <c>BB</c> to standard error, then fails on a
  /// character above 255 with the error of invalid data, writing nothing of it.
  /// </summary>
  [Test, Category("EndToEnd")]
  public void CSharp_Program_WritesTheBytes() {
    var module = Module(IrTextEncoding.Latin1,
      Host(IrHostOp.WriteOutput, new IrStrConst("\u00C9\u00CD\n")),
      Host(IrHostOp.WriteError, new IrStrConst("\u00BB")),
      Host(IrHostOp.WriteOutput, new IrStrConst("A\u0100")));
    var text = CSharpEmitter.Emit(module, CSharpProfile.Net100).Single().Content;
    var build = Directory.CreateTempSubdirectory("polypiler-streams-").FullName;
    try {
      var program = HostFilesEndToEndTests.BuildProgram(text + "\npublic static class PolypilerEntry { public static void Main() { Streams.Run(); } }\n", build);
      using var process = Process.Start(new ProcessStartInfo("dotnet", [program]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = build })!;
      using var output = new MemoryStream();
      using var error = new MemoryStream();
      var errors = process.StandardError.BaseStream.CopyToAsync(error);
      process.StandardOutput.BaseStream.CopyTo(output);
      errors.Wait();
      process.WaitForExit();
      Assert.That(output.ToArray(), Is.EqualTo(new byte[] { 0xC9, 0xCD, 0x0A }));
      Assert.That(error.ToArray()[0], Is.EqualTo(0xBB));
      Assert.That(System.Text.Encoding.Latin1.GetString(error.ToArray()), Does.Contain("codec can't encode character in position 1"));
      Assert.That(process.ExitCode, Is.Not.Zero);
    } finally {
      Directory.Delete(build, true);
    }
  }

}
