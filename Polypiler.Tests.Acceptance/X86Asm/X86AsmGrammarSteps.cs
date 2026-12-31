using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Frontends.X86.Asm;
using Polypiler.Core.Frontends.X86.Asm.Syntax;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Frontends.X86Asm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.X86Asm;

/// <summary>
/// Binds the scenarios of the x86 assembler grammar (#1684). The first runs nasm 3.02 with
/// <c>-f bin -Xvc -Werror</c> on every <c>*.asm</c> fixture, checks its verdict against the recorded
/// table (<c>tests/fixtures/x86-asm/verdicts.json</c>, written by <c>tooling/asm/nasm-verdicts.py</c>)
/// and the parser's against both: an accepted file parses, a refused one is refused at nasm's line, and
/// a file outside the subset is refused by name whatever nasm says.
/// </summary>
[Binding, Scope(Feature = "Intel-syntax assembler text from a grammar")]
public sealed partial class X86AsmGrammarSteps {

  private static readonly string _root = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "x86-asm");

  private string[] _fixtures = [];
  private readonly List<(string Fixture, bool Accepted, int? Line, X86AsmException? Refusal)> _verdicts = [];
  private string _text = "";
  private AsmListing? _listing;
  private X86AsmException? _refusal;

  [GeneratedRegex(@"\((?<line>\d+)\) : ")]
  private static partial Regex NasmLine();

  [Given("^every fixture under tests/fixtures/x86-asm$")]
  public void EveryFixture() {
    this._fixtures = Directory.GetDirectories(_root).Where(folder => Path.GetFileName(folder) != "golden")
      .SelectMany(folder => Directory.GetFiles(folder, "*.asm")).Order(StringComparer.Ordinal).ToArray();
    Assert.That(this._fixtures, Has.Length.GreaterThan(50));
  }

  [When("^the generated parser and nasm -Werror both decide it$")]
  public void BothDecide() {
    new RequiresToolchainAttribute("nasm").Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
    var scratch = Directory.CreateTempSubdirectory("polypiler-nasm-").FullName;
    try {
      foreach (var path in this._fixtures) {
        var result = new ProcessRunner().Run(["nasm", "-f", "bin", "-Xvc", "-Werror", path, "-o", Path.Combine(scratch, "out.bin")], TimeSpan.FromSeconds(30));
        var match = NasmLine().Match(result.StandardError + result.StandardOutput);
        X86AsmException? refusal = null;
        try {
          X86AsmGrammarParser.ReadSource(File.ReadAllText(path));
        } catch (X86AsmException exception) {
          refusal = exception;
        }

        var fixture = Path.GetRelativePath(_root, path).Replace('\\', '/');
        this._verdicts.Add((fixture, result.ExitCode == 0, match.Success ? int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture) : null, refusal));
      }
    } finally {
      Directory.Delete(scratch, recursive: true);
    }
  }

  [Then("^the verdicts agree with the recorded table$")]
  public void TheVerdictsAgreeWithTheTable() {
    var table = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(Path.Combine(_root, "verdicts.json")))!;
    Assert.That(this._verdicts.Select(verdict => verdict.Fixture), Is.EquivalentTo(table.Keys));
    foreach (var (fixture, accepted, line, _) in this._verdicts) {
      var recorded = table[fixture];
      Assert.That(accepted, Is.EqualTo(recorded.GetProperty("accepted").GetBoolean()), fixture);
      if (!accepted)
        Assert.That(line, Is.EqualTo(recorded.GetProperty("line").GetInt32()), fixture);
    }
  }

  [Then("^refusals carry a syntax, mnemonic or symbol diagnostic at nasm's line$")]
  public void RefusalsAgree() {
    foreach (var (fixture, accepted, line, refusal) in this._verdicts) {
      if (fixture.StartsWith("subset/", StringComparison.Ordinal)) {
        Assert.That(refusal?.Code, Is.EqualTo("PLY3781"), fixture);
      } else if (accepted) {
        Assert.That(refusal, Is.Null, $"{fixture}: {refusal?.Message}");
      } else {
        Assert.That(refusal?.Code, Is.AnyOf("PLY3780", "PLY3782", "PLY3783"), fixture);
        Assert.That(refusal!.OracleLine, Is.EqualTo(line), $"{fixture}: {refusal.Message}");
      }
    }
  }

  [Given("^the assembler text \"(.*)\" in bits (16|32|64)$")]
  public void TheText(string source, string bits) => this._text = $"bits {bits}\n{source}\n";

  [When("^the generated parser reads it$")]
  public void ItIsRead() {
    try {
      this._listing = X86AsmGrammarParser.ReadSource(this._text);
    } catch (X86AsmException exception) {
      this._refusal = exception;
    }
  }

  [Then("^the operand (\\d) is \"(.*)\"$")]
  public void TheOperandIs(int operand, string tree) {
    Assert.That(this._refusal, Is.Null, this._refusal?.Message);
    var instruction = (AsmInstruction)this._listing!.Lines[1].Statement!;
    Assert.That(AsmTreeText.Node(instruction.Operands[operand - 1]), Is.EqualTo(tree));
  }

  [Then("^the refusal is (PLY\\d{4}) naming '(.*)'$")]
  public void TheRefusalNames(string code, string name) {
    Assert.That(this._refusal?.Code, Is.EqualTo(code));
    Assert.That(this._refusal!.Message, Does.Contain($"'{name}'"));
  }

  [Then("^the listing holds only the bits line$")]
  public void OnlyTheBitsLine() => Assert.That(this._listing!.Lines.Select(line => line.Statement), Is.EqualTo(new AsmStatement[] { new AsmBits(new(1, 1), 32) }));

}
