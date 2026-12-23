using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Tests.Support;
using Polypiler.Tests.Tooling.Toolchains;
using Polypiler.Tooling.Cost;

namespace Polypiler.Tests.Optimize.Cost;

/// <summary>
/// The cost profiles the repository ships under <c>spec/targets</c> (#2201): each is measured, cites a report
/// that exists and is exactly what <c>polypiler-tooling cost derive</c> makes of that report, so no number in it
/// was typed by hand (rows 1, 5, 10 and 11 of the test design).
/// </summary>
[TestFixture]
public sealed class ShippedCostProfilesTests {

  private static readonly string[] _scalars = ["Add", "Subtract", "And", "Or", "Xor", "ShiftLeft", "ShiftRightLogical", "Multiply"];

  private static readonly string[] _bitOperations = ["RotateLeft", "RotateRight", "PopCount", "LeadingZeroCount", "TrailingZeroCount", "ByteSwap"];

  /// <summary>
  /// The forms each shipped profile prices: every form the backend emits for the profile. A bit operation has its
  /// native form only where the profile has the library call (C# from .NET Core 3.0, Math.clz32 from ECMAScript
  /// 2015); a 64-bit operator of ECMAScript 5 is the helper of the library or its inlined sequence.
  /// </summary>
  public static IReadOnlyList<string> FormsOf(string target, string operation) {
    var (op, type) = (operation[..operation.IndexOf('.')], operation[(operation.IndexOf('.') + 1)..]);
    if (_bitOperations.Contains(op))
      return target == "csharp/net10.0" || (target == "javascript/es2022" && op == "LeadingZeroCount") ? ["native", "sequence", "helper"] : ["sequence", "helper"];
    return target == "javascript/es5" && type == "u64" ? ["sequence", "helper"] : ["native"];
  }

  /// <summary>The operations every shipped profile prices: the six bit operations at u32 and the eight operators at u32 and u64.</summary>
  public static IEnumerable<string> Operations
    => _scalars.Select(op => op + ".u32").Concat(_scalars.Select(op => op + ".u64")).Concat(_bitOperations.Select(op => op + ".u32"));

  /// <summary>The targets that ship a cost profile.</summary>
  public static readonly string[] Targets = ["csharp/net10.0", "csharp/net2.0", "javascript/es5", "javascript/es2022"];

  /// <summary>
  /// What is wrong with the shipped cost profiles below a repository root: a file that does not load, is not
  /// measured, cites a report that does not exist, or differs from what <c>cost derive</c> makes of its report.
  /// </summary>
  public static IReadOnlyList<string> Problems(string root) {
    var problems = new List<string>();
    var targets = Path.Combine(root, "spec", "targets");
    foreach (var file in Directory.EnumerateFiles(targets, TargetCostProfile.FileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal)) {
      var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
      var target = Path.GetRelativePath(targets, Path.GetDirectoryName(file)!).Replace('\\', '/');
      TargetCostProfile profile;
      try {
        profile = TargetCostProfile.Load(file);
      } catch (CostProfileException exception) {
        problems.Add($"{relative}: {exception.Message}");
        continue;
      }
      if (profile.Source.Kind != CostSourceKind.Measured) {
        problems.Add($"{relative}: source.kind is fixture; a shipped profile is measured");
        continue;
      }
      var report = Path.Combine(root, profile.Source.Report!);
      if (!File.Exists(report)) {
        problems.Add($"{relative}: the report '{profile.Source.Report}' does not exist");
        continue;
      }
      string derived;
      try {
        derived = CostDerivation.Derive(File.ReadAllText(report), profile.Source.Report!, target);
      } catch (CostReportException exception) {
        problems.Add($"{relative}: {exception.Message}");
        continue;
      }
      if (derived != File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal))
        problems.Add($"{relative}: not what `polypiler-tooling cost derive` makes of '{profile.Source.Report}'");
    }
    return problems;
  }

  // Row 1, and that every number comes from the report.
  [Test]
  public void ShippedProfiles_AreMeasuredAndDerivedFromTheReportsTheyCite() {
    Assert.That(Problems(DocumentationChecks.Root), Is.Empty);
    var shipped = Directory.EnumerateFiles(Path.Combine(DocumentationChecks.Root, "spec", "targets"), TargetCostProfile.FileName, SearchOption.AllDirectories)
      .Select(file => Path.GetRelativePath(Path.Combine(DocumentationChecks.Root, "spec", "targets"), Path.GetDirectoryName(file)!).Replace('\\', '/'));
    Assert.That(shipped, Is.EquivalentTo(Targets));
  }

  // Rows 10 and 11.
  [TestCaseSource(nameof(Targets))]
  public void ShippedProfile_PricesExactlyTheFormsItsBackendEmits(string target) {
    var profile = TargetCostProfile.ForTarget(Path.Combine(DocumentationChecks.Root, "spec"), target);
    Assert.That(profile.Operations.Keys.Select(key => key.ToString()), Is.EquivalentTo(Operations));
    foreach (var (key, forms) in profile.Operations) {
      var listed = new[] { ("native", forms.Native is not null), ("sequence", forms.Sequence is not null), ("helper", forms.Helper is not null) }
        .Where(form => form.Item2).Select(form => form.Item1);
      Assert.That(listed, Is.EquivalentTo(FormsOf(target, key.ToString())), key.ToString());
    }
  }

  // Row 5: a file under spec/targets that is a fixture is refused.
  [Test]
  public void FixtureUnderSpecTargets_IsRefused() {
    using var tree = new ScratchFolder();
    File.Copy(CostFixtures.PathOf("wide"), tree.File("spec/targets/demo/p1/cost.yaml"), true);
    Assert.That(Problems(tree.Path), Is.EqualTo(new[] { "spec/targets/demo/p1/cost.yaml: source.kind is fixture; a shipped profile is measured" }));
  }

  [Test]
  public void MeasuredProfileWithoutItsReport_IsRefused() {
    using var tree = new ScratchFolder();
    var text = DocumentationChecks.ReadLf("spec/targets/javascript/es2022/cost.yaml");
    File.WriteAllText(tree.File("spec/targets/javascript/es2022/cost.yaml"), text);
    File.Delete(tree.File("docs/benchmarks/cost/javascript-es2022.json"));
    Assert.That(Problems(tree.Path), Is.EqualTo(new[] { "spec/targets/javascript/es2022/cost.yaml: the report 'docs/benchmarks/cost/javascript-es2022.json' does not exist" }));

    File.Copy(Path.Combine(DocumentationChecks.Root, "docs/benchmarks/cost/javascript-es2022.json"), tree.File("docs/benchmarks/cost/javascript-es2022.json"), true);
    Assert.That(Problems(tree.Path), Is.Empty);

    File.WriteAllText(tree.File("spec/targets/javascript/es2022/cost.yaml"), text.Replace("unknownTripCount: 16", "unknownTripCount: 17", StringComparison.Ordinal));
    Assert.That(Problems(tree.Path), Is.EqualTo(new[] { "spec/targets/javascript/es2022/cost.yaml: not what `polypiler-tooling cost derive` makes of 'docs/benchmarks/cost/javascript-es2022.json'" }));

    File.WriteAllText(tree.File("spec/targets/javascript/es2022/cost.yaml"), text.Replace("source:", "sauce:", StringComparison.Ordinal));
    Assert.That(Problems(tree.Path).Single(), Does.StartWith("spec/targets/javascript/es2022/cost.yaml: cost profile '").And.EndWith("sauce: unknown key"));

    File.WriteAllText(tree.File("docs/benchmarks/cost/javascript-es2022.json"), "{}");
    File.WriteAllText(tree.File("spec/targets/javascript/es2022/cost.yaml"), text);
    Assert.That(Problems(tree.Path), Is.EqualTo(new[] { "spec/targets/javascript/es2022/cost.yaml: report 'docs/benchmarks/cost/javascript-es2022.json': language is missing" }));
  }

}
