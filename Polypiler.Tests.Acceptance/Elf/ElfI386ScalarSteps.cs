using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Elf;

/// <summary>
/// Binds the Linux i386 ELF scalar scenarios (#1654). The native side runs the pinned executables where the host can
/// (Linux with i386 execution); elsewhere it uses the observations recorded with the fixtures, so that loading and the
/// recovered C# are tested on every host.
/// </summary>
[Binding, Scope(Feature = "Lift a Linux i386 scalar ELF executable")]
public sealed class ElfI386ScalarSteps {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "elf-i386-scalar");

  /// <summary>The recorded native stdout of <c>cdecl-values.elf</c>: <c>-33</c> and <c>Int32.MinValue</c> as little-endian dwords.</summary>
  private static readonly byte[] _recordedValues = Convert.FromHexString("dfffffff00000080");

  private const int RecordedStatus = 42;

  private readonly List<(string Input, string Export, string Address)> _cases = [];
  private readonly List<(int Exit, string Diagnostics, string Output)> _outcomes = [];
  private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("polypiler-elf-i386-");

  [Given("^the linked Linux i386 NativeSample with a sized polypiler_run symbol$")]
  public void NativeSample() {
    var input = Path.Combine(_fixtures, "native-sample.elf");
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))),
      Is.EqualTo("b65ecdac15b7bbf5c10b4ee4fc01da8081472d5896d7afd87287ed2b312f48fb"));
    this._cases.Add((input, "polypiler_run", ""));
  }

  [Given("^a linked cdecl fixture that reports the four return bytes$")]
  public void CdeclValues() {
    var input = Path.Combine(_fixtures, "cdecl-values.elf");
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))),
      Is.EqualTo("6a484edc7fa41f19ecbab86fb443db329b588cdaa1a0df79230ddd92d5308c4f"));
    this._cases.Add((input, "polypiler_run_signed", ""));
    this._cases.Add((input, "polypiler_run_wrapping", ""));
  }

  [Given("^an ELF32 cdecl fixture with an undefined outgoing argument or an invalid symbol range$")]
  public void Damaged() {
    var original = File.ReadAllBytes(Path.Combine(_fixtures, "cdecl-values.elf"));

    // mov dword [esp+4], 7 at 0x4010F7 becomes mov dword [esp+0], 7: the call at 0x4010FF lacks its second argument.
    var undefined = (byte[])original.Clone();
    var store = Find(undefined, [0xC7, 0x44, 0x24, 0x04, 0x07, 0x00, 0x00, 0x00]);
    undefined[store + 3] = 0x00;
    this._cases.Add((this.Write("undefined-argument.elf", undefined), "polypiler_run_signed", "0x4010FF"));

    // add_values (0x401128, 11 bytes) gets a size past the 512-byte budget.
    var range = (byte[])original.Clone();
    var symbol = Find(range, [0x28, 0x11, 0x40, 0x00, 0x0B, 0x00, 0x00, 0x00]);
    range[symbol + 5] = 0x10;
    this._cases.Add((this.Write("symbol-range.elf", range), "polypiler_run_signed", "0x401128"));
  }

  [When("^polypiler_run is translated from ELF to C#$")]
  [When("^its scalar function is lifted and run with the recorded inputs$")]
  [When("^its entry is translated from ELF to C#$")]
  public void Translate() {
    foreach (var (input, export, _) in this._cases) {
      var output = Path.Combine(this._work.FullName, "out-" + this._outcomes.Count);
      using var stdout = new StringWriter();
      using var stderr = new StringWriter();
      var exit = Program.Run(["translate", input, "--from", "elf", "--export", export, "--to", "csharp", "--opt", "none", "--output", output],
        stdout, stderr);
      this._outcomes.Add((exit, stderr.ToString(), output));
    }
  }

  [Then("^the compiled recovered entry and the native process both yield 42$")]
  public void BothYield42() {
    Assert.That(this.Recovered(0), Is.EqualTo(RecordedStatus));
    var native = Native(this._cases[0].Input);
    Assert.That(native?.Status ?? RecordedStatus, Is.EqualTo(RecordedStatus));
  }

  [Then("^the native and recovered Int32 values agree exactly$")]
  public void ValuesAgree() {
    var native = Native(this._cases[0].Input);
    var bytes = native?.Stdout ?? _recordedValues;
    Assert.That((native?.Status ?? 0, bytes), Is.EqualTo((0, _recordedValues)));
    Assert.That(new[] { this.Recovered(0), this.Recovered(1) },
      Is.EqualTo(new[] { BitConverter.ToInt32(bytes, 0), BitConverter.ToInt32(bytes, 4) }));
  }

  [Then("^the diagnostic names the native address and no source or success manifest is written$")]
  public void Refused() {
    for (var index = 0; index < this._cases.Count; ++index) {
      var (exit, diagnostics, output) = this._outcomes[index];
      Assert.That(exit, Is.Not.Zero, diagnostics);
      Assert.That(diagnostics, Does.Contain("PLY4091").And.Contain("at " + this._cases[index].Address));
      var written = Directory.Exists(output) ? Directory.GetFiles(output, "*", SearchOption.AllDirectories) : [];
      Assert.That(written.Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || Path.GetFileName(file) == "polypiler.manifest.json"), Is.Empty);
    }
  }

  [AfterScenario]
  public void Cleanup() => this._work.Delete(recursive: true);

  private object? Recovered(int index) {
    var (exit, diagnostics, output) = this._outcomes[index];
    Assert.That(exit, Is.Zero, diagnostics);
    var source = File.ReadAllText(Directory.EnumerateFiles(output, "*.cs").Single());
    return GeneratedCSharp.Compile(source, checkOverflow: true).Method("Run").Invoke(null, null);
  }

  private string Write(string name, byte[] bytes) {
    var path = Path.Combine(this._work.FullName, name);
    File.WriteAllBytes(path, bytes);
    return path;
  }

  private static int Find(byte[] haystack, byte[] needle) {
    var index = haystack.AsSpan().IndexOf(needle);
    Assert.That(index, Is.Not.Negative);
    Assert.That(haystack.AsSpan(index + 1).IndexOf(needle), Is.Negative, "the pattern is unique");
    return index;
  }

  /// <summary>Runs a pinned executable natively, or returns <see langword="null"/> when the host cannot run i386 Linux code.</summary>
  private static (int Status, byte[] Stdout)? Native(string file) {
    if (!OperatingSystem.IsLinux())
      return null;

    var directory = Directory.CreateTempSubdirectory("polypiler-elf-i386-native-");
    try {
      var copy = Path.Combine(directory.FullName, Path.GetFileName(file));
      File.Copy(file, copy);
      File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserExecute);
      using var process = Process.Start(new ProcessStartInfo(copy) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
      using var stdout = new MemoryStream();
      process.StandardOutput.BaseStream.CopyTo(stdout);
      var stderr = process.StandardError.ReadToEnd();
      if (!process.WaitForExit(30_000)) {
        process.Kill();
        Assert.Fail("the native process did not finish");
      }

      Assert.That(stderr, Is.Empty);
      return (process.ExitCode, stdout.ToArray());
    } catch (Win32Exception exception) {
      TestContext.Out.WriteLine($"native i386 execution unavailable ({exception.Message}); using the recorded observation");
      return null;
    } finally {
      directory.Delete(recursive: true);
    }
  }

}
