using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.BinaryFormats;

/// <summary>Exercises the linked ELF target with Linux process, Roslyn and LLVM oracles.</summary>
[Binding, Scope(Feature = "Emit linked Linux ELF executables")]
public sealed class LinkedElfSteps : IDisposable {

  private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("polypiler elf example ");
  private string _source = "";
  private string _profile = "";
  private int _status;
  private string _diagnostics = "";
  private bool _valid;

  private string Output => Path.Combine(this._directory.FullName, "native output");
  private string Executable => Path.Combine(this.Output, "kernel.elf");

  /// <summary>Copies the pinned test fixture to a path containing spaces.</summary>
  [Given("^the pinned NativeSample.cs$")]
  public void PinnedKernel() {
    var source = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "executable", "NativeSample.cs");
    var bytes = File.ReadAllBytes(source);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo("0af7de1f66fe0db34b3cc9c2a46ce532658eeccf3696fc1fd8e52917b564693b"));
    this._source = Path.Combine(this._directory.FullName, "native sample.cs");
    File.WriteAllBytes(this._source, bytes);
    this._valid = true;
  }

  /// <summary>Writes a well-typed C# program with an entry the target cannot use.</summary>
  [Given("^a C# kernel whose Run takes an int argument$")]
  public void InvalidEntry() => this.Write("public static int Run(int value) => value;");

  /// <summary>Writes a boundary case for exit status normalization.</summary>
  [Given(@"^a C# kernel whose Run returns (-?\d+)$")]
  public void Constant(int value) {
    this.Write($"public static int Run() => {value.ToString(CultureInfo.InvariantCulture)};");
    this._valid = true;
  }

  private void Write(string method) {
    this._source = Path.Combine(this._directory.FullName, "native source.cs");
    File.WriteAllText(this._source, "public static class NativeSample { " + method + " }");
  }

  /// <summary>Runs the real translate entry point with an explicit Linux target profile.</summary>
  [When(@"^it is translated to (linux-\S+)$")]
  public void Translate(string profile) {
    if (this._valid) {
      if (!OperatingSystem.IsLinux())
        Assert.Ignore("The linked ELF target requires a Linux host.");
      foreach (var tool in new[] { "clang", "lld", "llvm" })
        new RequiresToolchainAttribute(tool).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
    }

    this._profile = profile;
    (this._status, this._diagnostics) = Toolchain.Polypiler(false, this._directory.FullName,
      ["translate", this._source, "--from", "csharp", "--to", "elf", "--profile", profile,
        "--opt", "none", "--output", this.Output]);
  }

  /// <summary>Compares the executable's status with the independently compiled C# value.</summary>
  [Then(@"^the Linux process exits (\d+) without output$")]
  public void Executes(int expected) {
    Assert.That(this._status, Is.Zero, this._diagnostics);
    var original = (int)GeneratedCSharp.CompileSource(File.ReadAllText(this._source)).Method("Run").Invoke(null, [])!;
    Assert.That(unchecked((byte)original), Is.EqualTo(expected));
    var result = new ProcessRunner().Run([this.Executable], TimeSpan.FromSeconds(15));
    Assert.That(result.TimedOut, Is.False);
    Assert.That((result.ExitCode, result.StandardOutput, result.StandardError), Is.EqualTo((expected, "", "")));
  }

  /// <summary>Compares the selected container, symbols, sections and entry against LLVM.</summary>
  [Then("^Polypiler and LLVM identify an executable entry in the expected architecture$")]
  public void ReadsBack() {
    Assert.That(this._status, Is.Zero, this._diagnostics);
    var wide = this._profile == "linux-x86_64";
    var result = ImageBuilder.Load(this.Executable, null);
    Assert.That(result.Succeeded, Is.True, string.Join(Environment.NewLine, result.Problems));
    var loaded = result.Value!;
    using var oracleTool = new ElfCodecAcceptanceTests.ElfFixture();
    using var oracle = oracleTool.Oracle(this.Executable);
    ElfCodecAcceptanceTests.ElfFixture.Compare(loaded.Image, oracle.RootElement[0],
      wide ? "x64" : "x86", wide ? "long64" : "protected32", wide ? 62 : 3, wide, false);
    Assert.That(loaded.Image.ObjectType, Is.EqualTo("ET_EXEC"));
    Assert.That(loaded.IsDecodable(loaded.Image.Entries.Single()), Is.True);
    Assert.That(loaded.Image.Symbols.Any(symbol => symbol.Name == "polypiler_run" && symbol.Kind == SymbolKind.Function), Is.True);
  }

  /// <summary>Checks the unsupported-input diagnostic and absence of a published executable.</summary>
  [Then(@"^translation reports (PLY\d+) and writes no executable$")]
  public void Refuses(string code) {
    Assert.That(this._status, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(this._diagnostics, Does.Contain(code));
    Assert.That(File.Exists(this.Executable), Is.False);
  }

  /// <inheritdoc />
  public void Dispose() => this._directory.Delete(true);

}
