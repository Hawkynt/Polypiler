using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.String;

/// <summary>The shared case mapping (#2470): its names, the functions a call needs and the tables they read.</summary>
[TestFixture]
public sealed class IrCaseMappingTests {

  private static readonly IrCaseMapping _mapping = new("Ply");

  /// <summary>Error path: a prefix must name something.</summary>
  [TestCase(null)]
  [TestCase("")]
  public void Prefix_Empty_IsRefused(string? prefix)
    => Assert.That(() => new IrCaseMapping(prefix!), Throws.InstanceOf<ArgumentException>());

  /// <summary>Error path: the names and the functions must be given.</summary>
  [Test]
  public void Null_IsRefused() {
    Assert.That(() => _mapping.Closure(null!), Throws.ArgumentNullException);
    Assert.That(() => _mapping.Constants(null!), Throws.ArgumentNullException);
  }

  /// <summary>Happy path: every name carries the prefix.</summary>
  [Test]
  public void Names_CarryThePrefix() {
    Assert.That((_mapping.Lower, _mapping.Upper, _mapping.Fold), Is.EqualTo(("PlyStrLower", "PlyStrUpper", "PlyStrCasefold")));
    Assert.That(_mapping.Functions.Select(function => function.Name), Has.All.StartWith("Ply"));
    Assert.That(_mapping.Functions, Has.Count.EqualTo(10));
  }

  /// <summary>Equivalence classes: the lower mapping needs the final sigma rule, the fold its own table only, a name of no case function nothing.</summary>
  [TestCase("PlyStrLower", new[] { "PlyLowerIndex", "PlyCased", "PlyCaseIgnorable", "PlyCodePointAt", "PlyCasedAfter", "PlyStrLower" }, new[] { "PlyLowerKeys", "PlyLowerValues", "PlyCasedRanges", "PlyCaseIgnorableRanges" })]
  [TestCase("PlyStrCasefold", new[] { "PlyFoldIndex", "PlyCodePointAt", "PlyStrCasefold" }, new[] { "PlyFoldKeys", "PlyFoldValues" })]
  [TestCase("elsewhere", new string[0], new string[0])]
  public void Closure_TakesWhatTheCallNeeds(string called, string[] functions, string[] tables) {
    var closure = _mapping.Closure([called]);
    Assert.That(closure.Select(function => function.Name), Is.EqualTo(functions));
    Assert.That(_mapping.Constants(closure.Select(function => function.Name).ToHashSet()).Select(constant => constant.Name), Is.EqualTo(tables));
  }

  /// <summary>Boundaries: the tables pair every key with a value, keys ascending, and the ranges come in pairs.</summary>
  [Test]
  public void Tables_AreWellFormed() {
    foreach (var (keys, values) in new[] { (_mapping.LowerKeys, _mapping.LowerValues), (_mapping.UpperKeys, _mapping.UpperValues), (_mapping.FoldKeys, _mapping.FoldValues) }) {
      Assert.That(keys.Values, Has.Count.EqualTo(values.Strings.Count));
      Assert.That(keys.Values, Is.Ordered.Ascending);
    }

    foreach (var ranges in new[] { _mapping.CasedRanges, _mapping.CaseIgnorableRanges })
      Assert.That(ranges.Values.Count % 2, Is.Zero);

    Assert.That(IrCaseMapping.UpperMappings.Single(mapping => mapping.Point == 0xDF).Mapping, Is.EqualTo("SS"));
    Assert.That(IrCaseMapping.CasedPoints, Is.Not.Empty);
    Assert.That(IrCaseMapping.CaseIgnorablePoints, Is.Not.Empty);
  }

  /// <summary>The functions verify and run: the fold of a capital sigma and of a sharp s.</summary>
  [Test]
  public void Functions_Run() {
    var all = _mapping.Closure([_mapping.Lower, _mapping.Upper, _mapping.Fold]);
    var module = new IrModule("casing", [.. all], [.. _mapping.Constants(all.Select(function => function.Name).ToHashSet(StringComparer.Ordinal))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, _mapping.Fold, ["ΣSß"]), Is.EqualTo("σsss"));
    Assert.That(IrInterpreter.Call(module, _mapping.Upper, ["ß"]), Is.EqualTo("SS"));
  }

}
