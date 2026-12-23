using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The host files of #1760 in the backends: C# writes them on every profile, in C# its compiler accepts;
/// JavaScript writes them on node and refuses them in a browser; the backends without a file system
/// refuse each operation once, naming the profile.
/// </summary>
[TestFixture]
public sealed class HostFilesBackendTests {

  /// <summary>A module of every operation of the files: the scenarios of the errors, the misuse and the binary modes.</summary>
  private static IrModule Every()
    => HostFilesScenarios.Module(System.Text.Json.JsonDocument.Parse("""
      { "steps": [
        { "op": "open", "file": "f", "path": "t.txt", "mode": "w", "encoding": "utf-16", "newline": "crlf" },
        { "op": "write", "file": "f", "text": "a\n" },
        { "op": "read", "file": "f" },
        { "op": "readline", "file": "f" },
        { "op": "close", "file": "f" },
        { "op": "open", "file": "b", "path": "t.bin", "mode": "x", "binary": true },
        { "op": "write", "file": "b", "bytes": "00ff" },
        { "op": "read", "file": "b" },
        { "op": "readline", "file": "b" },
        { "op": "close", "file": "b" },
        { "op": "exists", "path": "t.bin" },
        { "op": "remove", "path": "t.bin" },
        { "op": "mkdir", "path": "d" },
        { "op": "listdir", "path": "d" },
        { "op": "size", "path": "t.txt" },
        { "op": "rmdir", "path": "d" }
      ] }
      """).RootElement);

  private static readonly string[] _refusals = ["HostOpen", "HostWrite", "HostRead", "HostReadLine", "HostClose", "HostExists", "HostRemove", "HostMakeDirectory", "HostList", "HostSize", "HostRemoveDirectory"];

  private static IEnumerable<CSharpProfile> CSharpProfiles => CSharpProfile.All;

  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_EveryProfile_WritesTheFilesItsCompilerAccepts(CSharpProfile profile) {
    Assert.That(CSharpEmitter.Check(Every(), profile), Is.Empty);
    var text = CSharpEmitter.Emit(Every(), profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  [Test]
  public void CSharp_WritesTheNestedClassesOfTheFiles() {
    var text = CSharpEmitter.Emit(Every(), CSharpProfile.Net100).Single().Content;
    Assert.That(text, Does.Contain("public sealed class HostFile").And.Contain("public class IoError : global::System.IO.IOException")
      .And.Contain("HostFile.Open(\"t.txt\", 1, 4, 3)").And.Contain(".ReadBytes(true)").And.Contain(".WriteText(").And.Contain("global::System.NotSupportedException")
      .And.Contain("HostFile.MakeDirectory(\"d\")").And.Contain("HostFile.List(\"d\")").And.Contain("HostFile.Size(\"t.txt\")").And.Contain("HostFile.RemoveDirectory(\"d\")"));
  }

  [Test]
  public void CSharp_AModuleOfAClassNamedHostFile_KeepsItsName() {
    var module = Every();
    var own = new IrClassType("HostFile");
    own.Inherit(null, []);
    own.Define([]);
    own.DefineMembers([], [], [], []);
    var text = CSharpEmitter.Emit(module with { Types = [own] }, CSharpProfile.Net100).Single().Content;
    Assert.That(text, Does.Contain("class HostFile_").And.Contain("HostFile_.Open(\"t.txt\"").And.Contain("public static HostFile_ Open("));
  }

  [Test]
  public void CSharp_WithoutTheRow_RefusesEachOperationOfTheFilesOnce() {
    var table = new CSharpCapabilities(CSharpCapabilities.Default.Rows.Where(row => row.Name != CSharpHostRows.Files));
    Assert.That(CSharpEmitter.Check(Every(), CSharpProfile.Net100, table).Select(problem => problem.Message),
      Is.EquivalentTo(_refusals.Select(name => $"host operation '{name}' cannot be expressed in profile 'net10.0': it has no file system")));
  }

  [Test]
  public void JavaScript_OnNode_WritesTheFilesOfFs() {
    var text = LegalizedJavaScript.Emit(Every(), JavaScriptProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("process.getBuiltinModule(\"fs\")").And.Contain("class IoError extends Error").And.Contain("this.kind = kind")
      .And.Contain("$fileOpen(\"t.txt\", 1, false, 4, 3)").And.Contain("new Uint8Array(read)")
      .And.Contain("$dirMake(\"d\")").And.Contain("$dirList(\"d\")").And.Contain("$fileSize(\"t.txt\")").And.Contain("$dirRemove(\"d\")"));
  }

  [Test]
  public void JavaScript_OfEcmaScript5_WritesTheFilesWithoutClasses() {
    var text = LegalizedJavaScript.Emit(Every(), JavaScriptProfile.Parse("es5", "cjs")).Single().Content;
    Assert.That(text, Does.Contain("function IoError(message, kind, path)").And.Contain("Array.prototype.slice.call(read)").And.Not.Contain("class "));
  }

  [Test]
  public void JavaScript_InABrowser_RefusesEachOperationOfTheFilesOnce()
    => Assert.That(JavaScriptEmitter.Check(Every(), JavaScriptProfile.Parse("es2022", "esm") with { Host = JavaScriptHost.Browser }).Select(problem => problem.Message),
      Is.SupersetOf(_refusals.Select(name => $"host operation '{name}' cannot be expressed in profile 'es2022': it has no file system")));

  [Test]
  public void JavaScript_TheScenarioOfTheIssue_IsRefusedInABrowser()
    => Assert.That(JavaScriptEmitter.Check(HostFilesScenarios.Module("write-universal"), JavaScriptProfile.Parse("es2022", "iife", "Lib")).Select(problem => problem.Message),
      Has.Member("host operation 'HostOpen' cannot be expressed in profile 'es2022': it has no file system"));

  [Test]
  public void JavaScript_AnIoErrorOfTheModule_HasNoKindOrPath() {
    var error = new IrLocal("error", IrType.Object(IrExceptionClass.IoError));
    var module = new IrModule("HostFiles", [new IrFunction("Run", true, IrType.I32, [], [error], new IrBlock([
      new IrDeclare(error, new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.Constructor(IrExceptionClass.IoError, 1), [new IrStrConst("m")])),
      new IrReturn(new IrFieldLoad(new IrLocalRef(error), IrExceptionClass.Kind))
    ]))]);
    Assert.That(JavaScriptEmitter.Emit(module, JavaScriptProfile.Default).Single().Content, Does.Contain("new IoError(\"m\")").And.Contain(".kind"));
  }

  [Test]
  public void Python_HasNoFileSystemYet() => Assert.That(PythonEmitter.Check(Every(), PythonProfile.Default), Is.Not.Empty);

  [Test]
  public void Rust_HasNoFileSystemYet() => Assert.That(RustEmitter.Check(Every(), RustProfile.Default), Is.Not.Empty);

}
