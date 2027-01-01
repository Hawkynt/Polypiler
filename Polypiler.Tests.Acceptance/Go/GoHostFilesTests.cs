using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.IR;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// What no recording of the host files covers in Go (#4583): standard input against the interpreter, renaming
/// against POSIX, a file nobody may read, and an <c>IoError</c> the program makes itself.
/// </summary>
[TestFixture, Category("EndToEnd"), Category("Layer.go"), RequiresToolchain("go")]
public sealed class GoHostFilesTests {

  private static readonly IrType _file = IrHostFiles.TextFileType, _error = IrType.Object(IrExceptionClass.IoError);

  private static IrStrConst S(string text) => new(text);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrExprStmt Out(params IrExpr[] parts) => new(IrHost.Of(IrHostOp.WriteOutput, parts.Length == 1 ? parts[0] : new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts)));

  private static IrModule Module(IrLocal[] locals, params IrStmt[] body) => new("HostFiles", [new IrFunction("Run", true, IrType.Void, [], locals, new IrBlock([.. body, new IrReturn(null)]))]);

  private static IrModule Steps(string steps) => HostFilesScenarios.Module(JsonDocument.Parse("{ \"steps\": [" + steps + "] }").RootElement);

  private static IReadOnlyList<(string Output, IReadOnlyDictionary<string, string> Files)> Run(string profile, IReadOnlyList<IrModule> modules, Action<string>? prepare = null, IReadOnlyList<string>? inputs = null) {
    Assert.That(modules.SelectMany(IrVerifier.Verify).Select(problem => problem.Message), Is.Empty);
    var translations = modules.Select(module => GoFixtures.Translate(module, GoProfile.Parse(profile))).ToList();
    Assert.That(translations.SelectMany(translation => translation.Problems), Is.Empty);
    return GoDriver.InDirectories([.. translations.Select(translation => translation.Files!)], prepare, inputs);
  }

  /// <summary>Two lines of standard input, a line of a second one, then the rest of the first, each in brackets.</summary>
  private static IrModule Lines() {
    var (file, second) = (new IrLocal("input", _file), new IrLocal("second", _file));
    IrStmt Bracketed(IrHostOp op, IrLocal from) => Out(S("["), IrHost.Of(op, R(from)), S("]"));
    return Module([file, second],
      new IrDeclare(file, IrHost.Of(IrHostOp.Input)), Bracketed(IrHostOp.ReadLine, file), Bracketed(IrHostOp.ReadLine, file),
      new IrDeclare(second, IrHost.Of(IrHostOp.Input)), Bracketed(IrHostOp.ReadLine, second), Bracketed(IrHostOp.Read, file),
      new IrExprStmt(IrHost.Of(IrHostOp.Close, R(file))), new IrExprStmt(IrHost.Of(IrHostOp.Close, R(file))));
  }

  /// <summary>
  /// In UTF-8, and a byte per character where the module asks for it (#3977): the harness gives and reads UTF-8, so that each byte
  /// of a character above ASCII has to be read as a character of its own and written as the same byte.
  /// </summary>
  [TestCase(IrTextEncoding.Utf8)]
  [TestCase(IrTextEncoding.Latin1)]
  public void StandardInput_IsReadAsTheInterpreterReadsIt(IrTextEncoding streams) {
    string[] inputs = ["a\nb\nc\n", "a\r\nb\rc", "a", "", "\n\nx", "\u00e4\u20ac\n\ud83d\ude00", "a\r", "\r\r\n"];
    var given = Run("go1.27", [.. inputs.Select(_ => Lines() with { StandardStreams = streams })], null, inputs).Select(run => run.Output);
    Assert.That(given, Is.EqualTo(inputs.Select(input => {
      var host = new FixedHost([], new Dictionary<string, string>()) { StandardInput = input };
      IrInterpreter.InstantiateHosted(Lines(), host).Call("Run", []);
      return host.Output;
    })));
  }

  /// <summary>A file <c>f</c> of one byte, a file <c>g</c>, an empty directory <c>e</c> and a directory <c>d</c> with a file.</summary>
  private static void Tree(string work) {
    File.WriteAllText(Path.Combine(work, "f"), "1");
    File.WriteAllText(Path.Combine(work, "g"), "22");
    Directory.CreateDirectory(Path.Combine(work, "e"));
    File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(work, "d")).FullName, "x"), "3");
  }

  private static readonly (string From, string To, string Expected)[] _renames = [
    ("f", "n", "-"), ("f", "g", "-"), ("f", "f", "-"), ("d", "n", "-"), ("d", "e", "-"), ("e", "n", "-"),
    ("none", "n", "!1:none"), ("f", "none/n", "!1:none/n"), ("f", "g/n", "!5:g/n"), ("f", "e", "!4:e"), ("f", "d", "!4:d"), ("d", "f", "!5:f"), ("e", "d", "!9:d")
  ];

  [Test]
  public void Rename_DoesWhatPosixDoes() {
    var runs = Run("go1.18", [.. _renames.Select(pair => Steps($$"""
      { "op": "rename", "path": "{{pair.From}}", "to": "{{pair.To}}" }, { "op": "exists", "path": "{{pair.From}}" }, { "op": "isdir", "path": "{{pair.To}}" }
      """))], Tree);
    Assert.Multiple(() => {
      foreach (var ((from, to, expected), run) in _renames.Zip(runs)) {
        var stays = expected != "-" ? from != "none" : from == to;
        var isDirectory = expected == "-" ? from is "d" or "e" : to is "d" or "e";
        Assert.That(run.Output, Is.EqualTo($"{expected}\n{(stays ? "true" : "false")}\n{(isDirectory ? "true" : "false")}\n"), $"{from} to {to}");
      }
    });
  }

  [Test]
  public void AFileWithoutPermission_IsPermissionDenied() {
    Assume.That(OperatingSystem.IsLinux() && Environment.UserName != "root", "a permission is denied to a user other than root on Linux");
    var steps = Steps("""{ "op": "open", "file": "f", "path": "secret", "mode": "r", "encoding": "utf-8", "newline": "universal" }, { "op": "remove", "path": "secret" }""");
    var run = Run("go1.27", [steps], work => {
      File.WriteAllText(Path.Combine(work, "secret"), "x");
      if (OperatingSystem.IsLinux())
        File.SetUnixFileMode(Path.Combine(work, "secret"), UnixFileMode.None);
    });
    Assert.That(run.Single().Output, Is.EqualTo("!2:secret\n-\n"));
  }

  [Test]
  public void StatusOfAPath_IsThatOfTheSystem() {
    var changed = IrHost.Of(IrHostOp.Modified, S("f"));
    var recent = new IrBinary(IrBinaryOp.LogicalAnd,
      new IrBinary(IrBinaryOp.Greater, changed, new IrBinary(IrBinaryOp.Subtract, IrHost.Of(IrHostOp.WallClock), new IrConst(IrType.I64, 600_000_000_000))),
      new IrBinary(IrBinaryOp.LessOrEqual, changed, new IrBinary(IrBinaryOp.Add, IrHost.Of(IrHostOp.WallClock), new IrConst(IrType.I64, 60_000_000_000))));
    var run = Run("go1.18", [Module([], Out(new IrConditional(recent, S("recent "), S("other "))), Out(IrHost.Of(IrHostOp.WorkingDirectory)))], Tree).Single();
    Assert.That(run.Output, Does.StartWith("recent ").And.EndsWith("work0"));
    Assert.That(Path.IsPathFullyQualified(run.Output["recent ".Length..]), run.Output);
  }

  /// <summary>Throws an exception in a <c>try</c> whose clause writes the kind, whether there is a path, and the message.</summary>
  private static IrStmt Caught(IrLocal error, IrStmt body) => new IrTry(new IrBlock([body]), [
    new IrCatch(IrExceptionClass.IoError, error, null, new IrBlock([Out(
      new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrFieldLoad(R(error), IrExceptionClass.Kind)]),
      new IrConditional(new IrIsNull(new IrFieldLoad(R(error), IrExceptionClass.Path)), S(" none "), S(" path ")),
      new IrFieldLoad(R(error), IrExceptionClass.Message), S("\n"))])),
    new IrCatch(IrExceptionClass.NullReferenceException, null, null, new IrBlock([Out(S("null\n"))])),
    new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([Out(S("other\n"))]))
  ], null);

  private static IrThrow Thrown(IrConstructor constructor, params IrExpr[] arguments) => new(new IrNew(_error, constructor, arguments));

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void AnIoErrorOfTheProgram_HasItsKindAndItsMessage(string profile) {
    var (error, file) = (new IrLocal("error", _error), new IrLocal("file", _file));
    var module = Module([error, file],
      Caught(error, Thrown(IrExceptionClass.IoErrorOfKind, S("bad data"), new IrConst(IrType.I32, (int)IrIoErrorKind.InvalidData))),
      Caught(error, Thrown(IrExceptionClass.Constructor(IrExceptionClass.IoError, 1), S("plain"))),
      Caught(error, Thrown(IrExceptionClass.Constructor(IrExceptionClass.IoError, 0))),
      Caught(error, new IrThrow(new IrNew(IrType.Object(IrExceptionClass.FormatException), IrExceptionClass.Constructor(IrExceptionClass.FormatException, 1), [S("text")]))),
      new IrDeclare(file, new IrNull(_file)),
      Caught(error, new IrExprStmt(IrHost.Of(IrHostOp.Read, R(file)))));
    Assert.That(Run(profile, [module]).Single().Output, Is.EqualTo("6 none bad data\n0 none plain\n0 none I/O error occurred.\nother\nnull\n"));
  }

}
