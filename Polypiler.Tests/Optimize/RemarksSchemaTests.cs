using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// #157 step 6: the JSON of <c>--remarks</c> satisfies <c>spec/schemas/remarks.schema.json</c>, and a translation
/// is deterministic - the same source gives the same output and the same remarks on every run.
/// </summary>
[TestFixture]
public sealed class RemarksSchemaTests {

  private static readonly JsonSchema _schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "remarks.schema.json")));

  private static readonly RemarkSite _site = new("F", "2.1");

  private static bool Valid(string json) => _schema.Evaluate(JsonDocument.Parse(json).RootElement).IsValid;

  [Test]
  public void NoRemarks_SatisfyTheSchema() => Assert.That(Valid(RemarkReport.Json([])), Is.True);

  [Test]
  public void AnApplication_WithAndWithoutItsProof_SatisfiesTheSchema()
    => Assert.That(Valid(RemarkReport.Json([new AppliedRemark("O0100", _site, null), new AppliedRemark("O0121", new("G", ""), "smt-bitvector", "Abs.i32[wrap] from compare-select")])), Is.True);

  [TestCaseSource(nameof(Reasons))]
  public void ARefusal_SatisfiesTheSchema_ForEveryReasonCode(RefusalReason reason)
    => Assert.That(Valid(RemarkReport.Json([new RefusedRemark("O0100", _site, reason, "what the check found")])), Is.True);

  private static IEnumerable<RefusalReason> Reasons() => Enum.GetValues<RefusalReason>();

  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "1", "status": "applied" } ] }""", true, TestName = "Schema_Decides(an application)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "", "status": "refused", "reason": "effects", "detail": "" } ] }""", true, TestName = "Schema_Decides(a refusal without a statement)")]
  [TestCase("""{ "schemaVersion": 2, "remarks": [] }""", false, TestName = "Schema_Decides(another version)")]
  [TestCase("""{ "remarks": [] }""", false, TestName = "Schema_Decides(no version)")]
  [TestCase("""{ "schemaVersion": 1 }""", false, TestName = "Schema_Decides(no remarks)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [], "more": 1 }""", false, TestName = "Schema_Decides(another member of the report)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O100", "function": "F", "statement": "1", "status": "applied" } ] }""", false, TestName = "Schema_Decides(a malformed number)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "0", "status": "applied" } ] }""", false, TestName = "Schema_Decides(a statement path from zero)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "1", "status": "kept" } ] }""", false, TestName = "Schema_Decides(another status)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "status": "applied" } ] }""", false, TestName = "Schema_Decides(no statement)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "1", "status": "applied", "proof": "smt-bitvector" } ] }""", false, TestName = "Schema_Decides(a proof without its detail)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "1", "status": "applied", "reason": "effects", "detail": "" } ] }""", false, TestName = "Schema_Decides(an application with a reason)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "1", "status": "refused", "detail": "" } ] }""", false, TestName = "Schema_Decides(a refusal without a reason)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "1", "status": "refused", "reason": "taste", "detail": "" } ] }""", false, TestName = "Schema_Decides(an unknown reason)")]
  [TestCase("""{ "schemaVersion": 1, "remarks": [ { "rule": "O0100", "function": "F", "statement": "1", "status": "refused", "reason": "effects", "detail": "", "proof": "x" } ] }""", false, TestName = "Schema_Decides(a refusal with a proof)")]
  public void Schema_Decides(string json, bool valid) => Assert.That(Valid(json), Is.EqualTo(valid));

  /// <summary>The fixtures of the recognition rules and of O0062, translated by the command line as a user runs it.</summary>
  private static IEnumerable<TestCaseData> Fixtures() {
    var root = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");
    foreach (var file in Directory.GetFiles(Path.Combine(root, "recognize"), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
      yield return new TestCaseData(file, "csharp", "csharp", "net10.0").SetName($"{nameof(Translate_IsDeterministic)}({Path.GetFileName(file)})");

    foreach (var file in Directory.GetFiles(Path.Combine(root, "optimize", "o0062"), "*.py").Order(StringComparer.Ordinal))
      yield return new TestCaseData(file, "python", "csharp", "net10.0").SetName($"{nameof(Translate_IsDeterministic)}({Path.GetFileName(file)})");
  }

  /// <summary>How often a fixture is translated; the measurement of PRD §4.2 asks for 20 runs with one distinct hash.</summary>
  private const int Runs = 20;

  [TestCaseSource(nameof(Fixtures)), Category("Slow")]
  public void Translate_IsDeterministic(string source, string from, string to, string profile) {
    var directory = Directory.CreateTempSubdirectory("polypiler-determinism-").FullName;
    try {
      var hashes = new HashSet<string>(StringComparer.Ordinal);
      for (var run = 0; run < Runs; ++run) {
        var output = Path.Combine(directory, $"out{run}");
        var remarks = Path.Combine(directory, $"remarks{run}.json");
        using var printed = new StringWriter();
        using var error = new StringWriter();
        var exitCode = Program.Run(["translate", source, "--from", from, "--to", to, "--profile", profile, "--output", output, "--remarks", remarks], printed, error);
        Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error.ToString());

        var report = File.ReadAllText(remarks);
        Assert.That(Valid(report), Is.True, report);
        hashes.Add(Hash(output, report));
      }

      Assert.That(hashes, Has.Count.EqualTo(1));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>The SHA-256 of every file a translation wrote, by its name, and of its remarks.</summary>
  private static string Hash(string output, string remarks) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var file in Directory.GetFiles(output, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) {
      hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(output, file) + "\n"));
      hash.AppendData(File.ReadAllBytes(file));
    }

    hash.AppendData(System.Text.Encoding.UTF8.GetBytes(remarks));
    return Convert.ToHexString(hash.GetHashAndReset());
  }

}
