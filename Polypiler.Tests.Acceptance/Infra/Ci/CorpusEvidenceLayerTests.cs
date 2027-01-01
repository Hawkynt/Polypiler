using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Gates;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Support;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Infra.Ci;

/// <summary>
/// A sample of both corpora, run for the dashboard (#4575): entries of CompressionWorkbench and PNGCrushCS
/// from C# and files of Cipher from JavaScript, both to C#, which needs no toolchain but the <c>dotnet</c>
/// the layer has. In CI the records go to <c>artifacts/corpus/gates</c>, which the job uploads with the
/// leg and <c>report dashboard</c> shows as the column <c>&lt;leg&gt;-corpus</c>; without a commit to
/// name, on a developer's machine, they go to a scratch folder.
/// </summary>
[TestFixture]
[Layer("corpus")]
public sealed class CorpusEvidenceLayerTests {

  private static readonly string[] _entries = ["checksum.adler", "codec.lzav", "image.bmp-rle"];

  private static readonly string[] _files = ["checksum/adler.js", "hash/sha256.js"];

  [Test, Category("EndToEnd")]
  public void ASampleOfBothCorpora_IsVerifiedEvidence() {
    var root = PrototypeFixture.RepositoryRoot;
    var scratch = Scratch.Create("polypiler-corpus-evidence-");
    try {
      var commit = Environment.GetEnvironmentVariable(GateRecorder.CommitVariable);
      var gates = commit is { Length: > 0 } ? Path.Combine(root, "artifacts", "corpus", "gates") : Path.Combine(scratch, "corpus", "gates");
      string[] common = ["--targets", "csharp", "--require", "csharp", "--polypiler", CSharpCorpusSteps.Polypiler()[^1], CorpusEvidence.Gates, gates, CorpusEvidence.Commit, commit is { Length: > 0 } ? commit : new('1', 40)];
      var runner = new ProcessRunner();
      Parallel.Invoke(
        () => Passes((output, error) => new CSharpCorpusCommand(runner, root).Run([.. _entries, "--work", Path.Combine(scratch, "csharp"), .. common], output, error)),
        () => Passes((output, error) => new CipherCommand(runner, root).Run(["kat", .. _files, "--work", Path.Combine(scratch, "cipher"), .. common], output, error)));

      var problems = new DiagnosticBag();
      var store = GateStore.Load(gates, problems);
      Assert.That(problems.Items.Select(problem => problem.Message), Is.Empty);
      foreach (var (language, profile, entries) in new[] { ("csharp", CSharpCorpusCommand.Profile, _entries), ("javascript", CipherCommand.Profile, _files) }) {
        var pair = store.Pairs.Single(pair => pair.From == language && pair.SourceProfile == profile && pair.To == "csharp");
        Assert.That((store.StateOf(pair), store.RefusedOf(pair)), Is.EqualTo((GateState.Verified, Array.Empty<RefusedEntry>())));
        Assert.That(entries, Is.SubsetOf(store.FixturesOf(pair).Where(entry => entry.State == GateState.Verified).Select(entry => entry.FixtureId)));
      }
    } finally {
      Scratch.Delete(scratch);
    }
  }

  private static void Passes(Func<TextWriter, TextWriter, int> run) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(run(output, error), Is.EqualTo(Program.Success), output + error.ToString());
  }

}
