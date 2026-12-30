using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Permutation;

/// <summary>
/// The audit of BitPerm's own test suite (#266, <c>docs/bitperm/test-audit.md</c>):
/// <c>tests/fixtures/bitperm-audit/audit.json</c> classifies each test that <c>tests.json</c> (#269) lists as
/// <c>asserting</c>, <c>vacuous</c> or <c>misnamed</c>. Every test is classified, every classified test
/// exists, and an asserting test names its assertion, which must be a line of the test's body. The suite
/// itself runs under node in <c>tests/features/permutation/perm-harness.feature</c>.
/// </summary>
[TestFixture]
public sealed class BitPermAuditTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string[] _classes = ["asserting", "vacuous", "misnamed"];

  private static JsonNode Load(string directory, string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(_fixtures, directory, name)))!;

  // The audit lies beside the export's folder: export.mjs --check owns every file in tests/fixtures/bitperm.
  private static JsonArray Audit() => Load("bitperm-audit", "audit.json")["tests"]!.AsArray();

  private static JsonArray Tests() => Load("bitperm", "tests.json").AsArray();

  /// <summary>
  /// What is wrong between an audit and the tests of <c>tests.json</c>, in the words of
  /// <c>tooling/bitperm/run-tests.mjs --audit</c>: a test without a classification, a classification
  /// of a test that no longer exists, a class that is none of the three.
  /// </summary>
  internal static IReadOnlyList<string> Problems(JsonArray audit, JsonArray tests) {
    static (int Index, string Name) Key(JsonNode? node) => ((int)node!["index"]!, (string)node["name"]!);
    var classified = audit.Select(Key).ToHashSet();
    var listed = tests.Select(Key).ToHashSet();
    var problems = new List<string>();
    foreach (var entry in audit)
      if (!_classes.Contains((string?)entry!["class"]))
        problems.Add($"bitperm audit: test {Key(entry).Index} '{Key(entry).Name}' has the unknown class '{(string?)entry["class"]}'");
    problems.AddRange(tests.Select(Key).Where(test => !classified.Contains(test)).Select(test => $"bitperm audit: test {test.Index} '{test.Name}' is not classified"));
    problems.AddRange(audit.Select(Key).Where(entry => !listed.Contains(entry)).Select(entry => $"bitperm audit: classified test '{entry.Name}' no longer exists"));
    return problems;
  }

  [Test]
  public void EveryTestIsClassified_AndEveryClassifiedTestExists()
    => Assert.That(Problems(Audit(), Tests()), Is.Empty);

  [Test]
  public void TheCountsAreTheOnesAuditedAtThePin() {
    var classes = Audit().GroupBy(entry => (string)entry!["class"]!).ToDictionary(group => group.Key, group => group.Count());
    Assert.Multiple(() => {
      Assert.That(Audit(), Has.Count.EqualTo(51));
      Assert.That(classes["asserting"], Is.EqualTo(47));
      Assert.That(classes["misnamed"], Is.EqualTo(1));
      Assert.That(classes["vacuous"], Is.EqualTo(3));
    });
  }

  [TestCase(20, "mul.findRoutings: avoids collision-prone patterns", "vacuous")]
  [TestCase(46, "mul.findRoutings: handles sparse source pattern", "vacuous")]
  [TestCase(47, "mul.findRoutings: rejects collision-prone patterns", "vacuous")]
  [TestCase(44, "mul no collision: 5 * [bits 0,2]", "misnamed")]
  [TestCase(1, "shl.canRoute: bit 0->4 should be possible", "asserting")]
  [TestCase(51, "mul 16-bit: larger patterns", "asserting")]
  public void ATest_HasItsClass(int index, string name, string expected) {
    var entry = Audit().Single(node => (int)node!["index"]! == index);
    Assert.That(((string)entry!["name"]!, (string)entry["class"]!), Is.EqualTo((name, expected)));
  }

  /// <summary>An asserting or misnamed test names an assertion that is a statement of its body and not a constant one; a vacuous one says why.</summary>
  [Test]
  public void EveryClassification_GivesItsEvidence() {
    var bodies = Tests().ToDictionary(test => (int)test!["index"]!, test => Normalized((string)test!["body"]!));
    Assert.Multiple(() => {
      foreach (var entry in Audit()) {
        var index = (int)entry!["index"]!;
        if ((string)entry["class"]! == "vacuous") {
          Assert.That((string?)entry["why"], Is.Not.Null.And.Not.Empty, $"test {index}");
          Assert.That(entry["assertion"], Is.Null, $"test {index}");
          continue;
        }

        var assertion = (string?)entry["assertion"];
        Assert.That(assertion, Is.Not.Null.And.Not.Empty, $"test {index}");
        Assert.That(bodies[index], Does.Contain(assertion), $"test {index}");
        Assert.That(assertion, Does.Not.StartWith("assert(true").And.Not.Contain("|| true"), $"test {index}");
      }
    });
  }

  [Test]
  public void AMisnamedTest_SaysWhatTheNameContradicts()
    => Assert.That((string?)Audit().Single(entry => (string)entry!["class"]! == "misnamed")!["why"], Does.Contain("collision exists"));

  [Test]
  public void AnUnclassifiedTest_IsReported() {
    var audit = Audit();
    audit.Remove(audit.Single(entry => (int)entry!["index"]! == 12));
    Assert.That(Problems(audit, Tests()), Is.EqualTo(new[] { "bitperm audit: test 12 'mul: no collision when bits spread without overlap' is not classified" }));
  }

  [Test]
  public void AStaleClassification_IsReported() {
    var audit = Audit();
    audit.Add(new JsonObject { ["index"] = 52, ["name"] = "gone", ["class"] = "asserting" });
    Assert.That(Problems(audit, Tests()), Is.EqualTo(new[] { "bitperm audit: classified test 'gone' no longer exists" }));
  }

  [Test]
  public void ARenamedTest_IsBothUnclassifiedAndStale() {
    var tests = Tests();
    tests[0]!["name"] = "renamed";
    Assert.That(Problems(Audit(), tests), Is.EqualTo(new[] {
      "bitperm audit: test 1 'renamed' is not classified",
      "bitperm audit: classified test 'shl.canRoute: bit 0->4 should be possible' no longer exists"
    }));
  }

  [Test]
  public void AnUnknownClass_IsReported() {
    var audit = Audit();
    audit[0]!["class"] = "weak";
    Assert.That(Problems(audit, Tests()), Is.EqualTo(new[] { "bitperm audit: test 1 'shl.canRoute: bit 0->4 should be possible' has the unknown class 'weak'" }));
  }

  /// <summary>The body with every run of white space as one blank, the form the audit quotes an assertion in.</summary>
  private static string Normalized(string body) => string.Join(' ', body.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

}
