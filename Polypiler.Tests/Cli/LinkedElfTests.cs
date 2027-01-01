using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Cli.Verify;
using Polypiler.Core;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Cli;

/// <summary>Unit tests for the linked Linux ELF target and its IR, profile, tool and validation contracts.</summary>
[TestFixture]
public sealed class LinkedElfTests {

  [TestCase("public static int Run(int value) => value;", "Run")]
  [TestCase("public static int Other() => 42;", "Run")]
  [TestCase("private static int Run() => 42;", "Run")]
  [TestCase("public static long Run() => 42L;", "Run")]
  [TestCase("public static int Run() { int x = 3; return x - 1; }", "Subtract")]
  [TestCase("public static int Run() { int x = 3; return checked(x + 1); }", "AddChecked")]
  [TestCase("public static int Run() { int x = 3; return -x; }", "IrUnary")]
  [TestCase("public static int Run() { if (true) return 1; return 0; }", "IrIf")]
  [TestCase("public static int Run() => F(1L); private static int F(long x) => 1;", "Int32")]
  [TestCase("public static int Run() { long x = 1L; return (int)x; }", "Int32")]
  [TestCase("private static int _g; public static int Run() => _g;", "module data")]
  [TestCase("private const string S = \"x\"; public static int Run() => 1;", "module data")]
  public void RefusesUnsupportedKernelsBeforeInvokingAToolchain(string methods, string reason) {
    var (status, output, error, written, _) = Translate(methods, "linux-x86_64");
    Assert.That(status, Is.EqualTo((int)ExitCode.UnsupportedConstruct), error);
    Assert.That(error, Does.Contain("PLY4080").And.Contain(reason));
    Assert.That(output, Is.Empty);
    Assert.That(written, Is.False);
  }

  [Test]
  public void CheckPropagatesIrVerifierDiagnosticsAndRefusesForeignFunctionsAndNonInt32Expressions() {
    var badVerifier = new IrModule("Bad", [
      new("Run", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I64, 1))]))
    ]);
    var verified = LinkedElf.Check(badVerifier);
    Assert.That(verified, Is.Not.Empty);
    Assert.That(verified[0].Code, Is.Not.EqualTo("PLY4080"));

    var foreign = new IrModule("Foreign", [
      new("Run", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))]))
    ]) {
      ForeignFunctions = [new("ext", false, "libc", IrType.I32, [])]
    };
    Assert.That(LinkedElf.Check(foreign).Single().Code, Is.EqualTo("PLY4080"));

    var nonI32Expr = new IrModule("Expr", [
      new("Run", true, IrType.I32, [], [], new IrBlock([
        new IrReturn(new IrConvert(IrType.I32, new IrConst(IrType.I64, 1)))
      ]))
    ]);
    var exprProblems = LinkedElf.Check(nonI32Expr);
    Assert.That(exprProblems.Single().Code, Is.EqualTo("PLY4080"));
    Assert.That(exprProblems.Single().Message, Does.Contain("IrConvert"));
  }

  [Test]
  public void RejectsAnUnknownProfile() {
    var (status, _, error, written, _) = Translate("public static int Run() => 42;", "linux-arm64");
    Assert.That(status, Is.EqualTo((int)ExitCode.UsageError));
    Assert.That(error, Does.Contain("linux-arm64"));
    Assert.That(written, Is.False);
  }

  [Test]
  public void ListsBothLinuxProfilesAsExternalLinkerTargets() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run(["targets"], output, error), Is.Zero, error.ToString());
    using var doc = JsonDocument.Parse(output.ToString());
    var elf = doc.RootElement.EnumerateArray().Single(entry => entry.GetProperty("backend").GetString() == "elf");
    Assert.That(elf.GetProperty("usesExternalLinker").GetBoolean(), Is.True);
    Assert.That(elf.GetProperty("profiles").EnumerateArray().Select(p => p.GetString()).ToArray(),
      Is.EqualTo(new[] { "linux-i386", "linux-x86_64" }));
  }

  [TestCase(null, true, "x86_64-unknown-linux-gnu", "elf_x86_64")]
  [TestCase("linux-x86_64", true, "x86_64-unknown-linux-gnu", "elf_x86_64")]
  [TestCase("linux-i386", false, "i386-unknown-linux-gnu", "elf_i386")]
  [Platform(Include = "Linux")]
  public void LinksValidatesAndPublishesExecutableWithBuildManifestRole(string? profile, bool wide, string expectedTriple, string expectedMachine) {
    if (!OperatingSystem.IsLinux())
      return;

    var tools = Directory.CreateTempSubdirectory("polypiler elf ok tools ");
    try {
      var elfBytes = ValidElf(wide);
      var fixtureElf = Path.Combine(tools.FullName, "sample output.elf");
      var logFile = Path.Combine(tools.FullName, "invocations.log");
      File.WriteAllBytes(fixtureElf, elfBytes);
      WriteScript(tools.FullName, "clang", $"printf 'clang:%s\\n' \"$*\" >> '{logFile}'");
      WriteScript(tools.FullName, "ld.lld", $"printf 'lld:%s\\n' \"$*\" >> '{logFile}'\ncp '{fixtureElf}' kernel.elf");

      using var _ = LinkedElf.UseResolver(new PathToolchainResolver(tools.FullName, []));
      var (status, output, error, written, result) = Translate(
        "public static int Add(int a, int b) => unchecked(a + b); public static int Run() { int v = Add(20, 22); v = unchecked(v + 0); return v; }",
        profile);

      Assert.That(status, Is.Zero, error);
      Assert.That(error, Is.Empty);
      Assert.That(output, Does.Contain("kernel.elf"));
      Assert.That(written, Is.True);
      Assert.That(result.ExecutableBytes, Is.EqualTo(elfBytes));
      Assert.That(result.IsUserExecutable, Is.True);

      using var manifest = JsonDocument.Parse(result.ManifestJson);
      Assert.That(manifest.RootElement.GetProperty("target").GetProperty("profile").GetString(),
        Is.EqualTo(profile ?? LinkedElf.DefaultProfile));
      var outputEntry = manifest.RootElement.GetProperty("outputs").EnumerateArray().Single();
      Assert.That(outputEntry.GetProperty("path").GetString(), Is.EqualTo("kernel.elf"));
      Assert.That(outputEntry.GetProperty("role").GetString(), Is.EqualTo("build"));

      var log = File.ReadAllText(logFile);
      Assert.That(log, Does.Contain($"--target={expectedTriple}").And.Contain($"-m {expectedMachine}").And.Contain("-static"));
    } finally {
      tools.Delete(true);
    }
  }

  [TestCase("", "", 1, "PLY0021", "clang")]
  [TestCase("exit 0", "", 1, "PLY0021", "ld.lld")]
  [TestCase("echo compile boom >&2; exit 17", "exit 0", 6, "PLY0030", "compile ELF kernel")]
  [TestCase("exit 0", "exit 0", 6, "PLY0030", "validate ELF executable")]
  [TestCase("exit 0", "printf corrupt > kernel.elf", 6, "PLY0030", "validate ELF executable")]
  [Platform(Include = "Linux")]
  public void RefusesToolFailuresWithoutPublishing(string clang, string lld, int expected, string code, string step) {
    if (!OperatingSystem.IsLinux())
      return;

    var tools = Directory.CreateTempSubdirectory("polypiler elf failing tools ");
    try {
      if (clang.Length > 0)
        WriteScript(tools.FullName, "clang", clang);
      if (lld.Length > 0)
        WriteScript(tools.FullName, "ld.lld", lld);

      using var _ = LinkedElf.UseResolver(new PathToolchainResolver(tools.FullName, []));
      var (status, output, error, written, _) = Translate("public static int Run() => 42;", "linux-x86_64");
      Assert.That(status, Is.EqualTo(expected), error);
      Assert.That(error, Does.Contain(code).And.Contain(step));
      Assert.That(output, Is.Empty);
      Assert.That(written, Is.False);
    } finally {
      tools.Delete(true);
    }
  }

  [TestCase("wrong-arch")]
  [TestCase("dynamic-interp")]
  [TestCase("non-executable-entry")]
  [Platform(Include = "Linux")]
  public void RefusesStructurallyInvalidLinkedElfImages(string defect) {
    if (!OperatingSystem.IsLinux())
      return;

    var tools = Directory.CreateTempSubdirectory("polypiler elf invalid image ");
    try {
      var badElf = defect switch {
        "wrong-arch" => ValidElf(wide: false),
        "dynamic-interp" => ValidElf(wide: true, sectionName: ".interp"),
        "non-executable-entry" => ValidElf(wide: true, executableSection: false),
        _ => throw new ArgumentOutOfRangeException(nameof(defect))
      };
      var fixtureElf = Path.Combine(tools.FullName, "bad.elf");
      File.WriteAllBytes(fixtureElf, badElf);
      WriteScript(tools.FullName, "clang", "exit 0");
      WriteScript(tools.FullName, "ld.lld", $"cp '{fixtureElf}' kernel.elf");

      using var _ = LinkedElf.UseResolver(new PathToolchainResolver(tools.FullName, []));
      var (status, output, error, written, _) = Translate("public static int Run() => 42;", "linux-x86_64");
      Assert.That(status, Is.EqualTo((int)ExitCode.TargetBuildFailure), error);
      Assert.That(error, Does.Contain("PLY0030").And.Contain("validate ELF executable"));
      Assert.That(output, Is.Empty);
      Assert.That(written, Is.False);
    } finally {
      tools.Delete(true);
    }
  }

  [Test]
  [Platform(Include = "Linux")]
  public void RefusesUnexecutableToolBinaryWithBuildFailed() {
    if (!OperatingSystem.IsLinux())
      return;

    var tools = Directory.CreateTempSubdirectory("polypiler elf win32 ");
    try {
      var clang = Path.Combine(tools.FullName, "clang");
      File.WriteAllText(clang, "#!/nonexistent/polypiler/shell\n");
      File.SetUnixFileMode(clang, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
      WriteScript(tools.FullName, "ld.lld", "exit 0");

      using var _ = LinkedElf.UseResolver(new PathToolchainResolver(tools.FullName, []));
      var (status, output, error, written, _) = Translate("public static int Run() => 42;", "linux-x86_64");
      Assert.That(status, Is.EqualTo((int)ExitCode.TargetBuildFailure), error);
      Assert.That(error, Does.Contain("PLY0030"));
      Assert.That(output, Is.Empty);
      Assert.That(written, Is.False);
    } finally {
      tools.Delete(true);
    }
  }

  private static void WriteScript(string directory, string name, string command) {
    var path = Path.Combine(directory, name);
    File.WriteAllText(path, "#!/bin/sh\n" + command + "\n");
    if (OperatingSystem.IsLinux())
      File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
  }

  private static byte[] ValidElf(bool wide, string sectionName = ".text", bool executableSection = true) {
    var header = wide ? 64 : 52;
    var entrySize = wide ? 64 : 40;
    var names = System.Text.Encoding.ASCII.GetBytes("\0.shstrtab\0" + sectionName + "\0");
    var nameOffset = header + 3 * entrySize;
    var codeOffset = nameOffset + names.Length;
    var data = new byte[codeOffset + 4];
    "\u007fELF"u8.CopyTo(data);
    data[4] = wide ? (byte)2 : (byte)1;
    data[5] = 1;
    data[6] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 2); // ET_EXEC
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), wide ? (ushort)62 : (ushort)3);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 1);
    WriteWord(data, 24, 0x4000, wide);
    WriteWord(data, wide ? 40 : 32, header, wide);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(wide ? 52 : 40), (ushort)header);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(wide ? 58 : 46), (ushort)entrySize);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(wide ? 60 : 48), 3);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(wide ? 62 : 50), 1);

    var namesHeader = header + entrySize;
    var codeHeader = namesHeader + entrySize;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(namesHeader), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(namesHeader + 4), 3);
    WriteWord(data, namesHeader + (wide ? 24 : 16), nameOffset, wide);
    WriteWord(data, namesHeader + (wide ? 32 : 20), names.Length, wide);

    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(codeHeader), 11);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(codeHeader + 4), 1);
    WriteWord(data, codeHeader + 8, executableSection ? 6 : 2, wide);
    WriteWord(data, codeHeader + (wide ? 16 : 12), 0x4000, wide);
    WriteWord(data, codeHeader + (wide ? 24 : 16), codeOffset, wide);
    WriteWord(data, codeHeader + (wide ? 32 : 20), 4, wide);

    names.CopyTo(data, nameOffset);
    new byte[] { 0x90, 0x90, 0x90, 0xC3 }.CopyTo(data, codeOffset);
    return data;
  }

  private static void WriteWord(byte[] data, int offset, int value, bool wide) {
    if (wide)
      BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), (ulong)value);
    else
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), (uint)value);
  }

  private sealed record TranslatedArtifacts(byte[] ExecutableBytes, bool IsUserExecutable, string ManifestJson);

  private static (int Status, string Output, string Error, bool Written, TranslatedArtifacts Artifacts) Translate(string methods, string? profile) {
    var directory = Directory.CreateTempSubdirectory("polypiler elf test ");
    try {
      var source = Path.Combine(directory.FullName, "native source.cs");
      var target = Path.Combine(directory.FullName, "native output");
      File.WriteAllText(source, "public static class Kernel { " + methods + " }");
      using var output = new StringWriter();
      using var error = new StringWriter();
      string[] args = profile is null
        ? ["translate", source, "--from", "csharp", "--to", "elf", "--opt", "none", "--output", target]
        : ["translate", source, "--from", "csharp", "--to", "elf", "--profile", profile, "--opt", "none", "--output", target];
      var status = Program.Run(args, output, error);
      var elfPath = Path.Combine(target, "kernel.elf");
      var written = File.Exists(elfPath);
      var manifestPath = Path.Combine(target, "polypiler.manifest.json");
      var artifacts = new TranslatedArtifacts(
        written ? File.ReadAllBytes(elfPath) : [],
        written && OperatingSystem.IsLinux() && (File.GetUnixFileMode(elfPath) & UnixFileMode.UserExecute) != 0,
        File.Exists(manifestPath) ? File.ReadAllText(manifestPath) : "");
      return (status, output.ToString(), error.ToString(), written, artifacts);
    } finally {
      directory.Delete(true);
    }
  }

}
