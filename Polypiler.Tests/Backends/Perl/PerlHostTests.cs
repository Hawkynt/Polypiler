using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The operations of the process (ADR 0010) in Perl: <c>console.log</c> and <c>console.warn</c> of a
/// translation reach them. Writes are UTF-8 with the surrogate pairs of a string joined; the files and
/// the clock are refused.
/// </summary>
[TestFixture]
public sealed class PerlHostTests {

  private static IrModule ProcessModule() {
    var name = L("name", IrType.String);
    var code = L("code", IrType.I32);
    return new IrModule("Proc", [
      Function("speak", IrType.Void, [],
        new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrStrConst("h\u00e9 \u20ac \ud83d\ude00 \ud800!\n"))),
        new IrExprStmt(IrHost.Of(IrHostOp.WriteError, new IrStrConst("warned\n"))),
        new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrNull(IrType.String))),
        new IrReturn(null)),
      Function("env", IrType.String, [name], new IrReturn(IrHost.Of(IrHostOp.Environment, R(name)))),
      Function("platform", IrType.String, [], new IrReturn(IrHost.Of(IrHostOp.Platform))),
      Function("program", IrType.String, [], new IrReturn(IrHost.Of(IrHostOp.Program))),
      Function("arguments", IrType.I32, [], new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [IrHost.Of(IrHostOp.Arguments)]))),
      Function("leave", IrType.Void, [code], new IrExprStmt(IrHost.Of(IrHostOp.Exit, R(code))), new IrReturn(null))
    ]);
  }

  [Test]
  public void ProcessOperations_RunUnderPerl() {
    var module = ProcessModule();
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var (exit, stdout, stderr) = Run(Emit(module), """
      Proc::speak();
      die "env\n" unless Proc::env('PLY_HOST_TEST') eq 'set' && !defined Proc::env('PLY_HOST_UNSET');
      die "platform\n" unless Proc::platform() eq ($^O eq 'linux' ? 'linux' : $^O eq 'darwin' ? 'darwin' : $^O eq 'MSWin32' ? 'windows' : 'other');
      die "program\n" unless Proc::program() =~ m{run\.pl\z} && File::Spec->file_name_is_absolute(Proc::program());
      die "arguments\n" unless Proc::arguments() == 2;
      Proc::leave(3);
      print "not reached\n";
      """);
    Assert.That(stderr, Is.EqualTo("warned\n"));
    Assert.That(stdout, Is.EqualTo("h\u00e9 \u20ac \ud83d\ude00 \ufffd!\n"));
    Assert.That(exit, Is.EqualTo(3));
  }

  /// <summary>Standard streams of a byte per character (#3977): the characters C3 and 89 are the two bytes the harness reads as one character of UTF-8.</summary>
  [Test]
  public void ByteStreams_WriteAByteForACharacter() {
    var text = L("text", IrType.String);
    var module = new IrModule("Proc", [
      Function("put", IrType.Void, [text], new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, R(text))), new IrReturn(null)),
      Function("warned", IrType.Void, [], new IrExprStmt(IrHost.Of(IrHostOp.WriteError, new IrStrConst("w\n"))), new IrReturn(null))
    ]) { StandardStreams = IrTextEncoding.Latin1 };
    var (exit, stdout, stderr) = Run(Emit(module), """
      Proc::put(chr(0xC3) . chr(0x89));
      Proc::put(undef);
      Proc::warned();
      eval { Proc::put('A' . chr(0x100)); 1 } and die "above 255\n";
      print $@;
      """);
    Assert.That((exit, stdout, stderr), Is.EqualTo((0, "\u00C9codec can't encode a character above 255\n", "w\n")));
  }

  [TestCase(IrHostOp.LocalOffset)]
  [TestCase(IrHostOp.Input)]
  public void FilesAndClock_AreRefused(IrHostOp op) {
    var module = new IrModule("Refused", [Function("f", IrType.Void, [], new IrExprStmt(op == IrHostOp.LocalOffset ? IrHost.Of(op, new IrConst(IrType.I64, 0L)) : IrHost.Of(op)), new IrReturn(null))]);
    Assert.That(Problems(module), Has.Some.Contains($"PLY1751: operation '{IrHostOperations.Name(op)}'"));
  }

  private static (int Exit, string Stdout, string Stderr) Run(string moduleSource, string driverBody) {
    var dir = Path.Combine(Path.GetTempPath(), "polypiler-perl-host-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try {
      File.WriteAllText(Path.Combine(dir, "Proc.pm"), moduleSource);
      var script = Path.Combine(dir, "run.pl");
      File.WriteAllText(script, $"use strict;\nuse warnings;\nuse lib '.';\nuse File::Spec;\nuse Proc;\n{driverBody}\n");
      var psi = new ProcessStartInfo(PerlTool.Executable) {
        WorkingDirectory = dir,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        StandardOutputEncoding = System.Text.Encoding.UTF8
      };
      psi.ArgumentList.Add("run.pl");
      psi.ArgumentList.Add("a");
      psi.ArgumentList.Add("b");
      psi.Environment["PLY_HOST_TEST"] = "set";
      psi.Environment.Remove("PLY_HOST_UNSET");
      using var process = Process.Start(psi)!;
      var stdout = process.StandardOutput.ReadToEnd();
      var stderr = process.StandardError.ReadToEnd();
      process.WaitForExit();
      return (process.ExitCode, stdout.Replace("\r\n", "\n", StringComparison.Ordinal), stderr.Replace("\r\n", "\n", StringComparison.Ordinal));
    } finally {
      Directory.Delete(dir, true);
    }
  }

}
