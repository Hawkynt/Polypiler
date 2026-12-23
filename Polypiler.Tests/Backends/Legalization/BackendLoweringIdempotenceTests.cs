using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Legalization;

/// <summary>
/// Legalization leaves its own output as it is (#2162 step B): every backend and profile, given a module it
/// legalized - its helpers bound in - returns the same module again, by the IR text. A return from the passes
/// over the legalized module to the rules legalizes the functions they changed once more, and must not
/// bind a helper twice or rewrite what it wrote. The full matrix of the prototype fixtures is slow; the
/// first fixtures in every backend's first profile are the fast slice.
/// </summary>
[TestFixture]
public sealed class BackendLoweringIdempotenceTests {

  private static readonly string _sources = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype");

  private static readonly Lazy<IReadOnlyList<(string Source, IrModule Module)>> _modules = new(() => [
    .. GoldenOutputs.All.Select(source => (source, Module: Imported(source))).Where(item => item.Module is not null).Select(item => (item.source, item.Module!))
  ]);

  private static IrModule? Imported(string source) {
    var path = Path.Combine(_sources, source.Replace('/', Path.DirectorySeparatorChar));
    var text = File.ReadAllText(path);
    var module = GoldenOutputs.LanguageOf(source) == "csharp"
      ? CSharpFrontend.Import(Path.GetFileName(path), text).Module
      : JavaScriptFrontend.Import(Path.GetFileName(path), text).Module;
    return module is null ? null : Optimizer.Run(module, new OptimizerOptions { Target = RuleTarget.Neutral }).Module;
  }

  private static IEnumerable<TestCaseData> Matrix()
    => from target in TranslateCommand.SupportedTargets()
       from profile in target.Profiles
       select new TestCaseData(target.Backend, profile).SetName($"LoweringTwice({target.Backend}, {profile})");

  private static IEnumerable<TestCaseData> Slice()
    => TranslateCommand.SupportedTargets().Select(target => new TestCaseData(target.Backend, target.Profiles[0]).SetName($"LoweringTwiceSlice({target.Backend}, {target.Profiles[0]})"));

  /// <summary>The fixtures a module of which the backend legalizes twice, and those where the second legalization differs.</summary>
  private static void LegalizesOnce(string backend, string profile, IEnumerable<(string Source, IrModule Module)> modules) {
    var options = new Dictionary<string, string> { ["--to"] = backend, ["--profile"] = profile };
    var differing = new List<(string Source, string Once, string Twice)>();
    foreach (var (source, module) in modules) {
      IrModule once;
      try {
        once = TranslateCommand.Legalize(module, options);
      } catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException or InvalidDataException) {
        // A module the backend cannot legalize is refused by translate; there is nothing to legalize twice.
        continue;
      }

      var twice = TranslateCommand.Legalize(once, options);
      var (first, second) = (IrText.Of(once), IrText.Of(twice));
      if (first != second)
        differing.Add((source, first, second));
    }

    Assert.That(differing.Select(item => item.Source), Is.Empty,
      differing.Count == 0 ? "" : $"first difference, {differing[0].Source}:\n--- once\n{differing[0].Once}\n--- twice\n{differing[0].Twice}");
  }

  [Category("Slow")]
  [TestCaseSource(nameof(Matrix))]
  public void EveryFixture_IsLegalizedOnce(string backend, string profile) => LegalizesOnce(backend, profile, _modules.Value);

  [TestCaseSource(nameof(Slice))]
  public void TheFirstFixtures_AreLegalizedOnce(string backend, string profile)
    => LegalizesOnce(backend, profile, PrototypeFixture.First.Select(name => (name, Optimizer.Run(PrototypeFixture.Imported(name), new OptimizerOptions { Target = RuleTarget.Neutral }).Module)));

}
