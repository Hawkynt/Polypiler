using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The compatibility contract (ADR 0014, #1999): which observable behaviour a translation keeps, by
/// level and by dimension.
/// </summary>
[TestFixture]
public sealed class CompatibilityContractTests {

  /// <summary>Every level keeps the results, the traps, the memory at effect points, the external effects and the floating-point tolerance.</summary>
  [Test]
  public void EveryLevel_KeepsTheSemanticDimensions([Values] CompatibilityLevel level, [Values(CompatibilityDimension.Results, CompatibilityDimension.Traps, CompatibilityDimension.MemoryAtEffects,
    CompatibilityDimension.ExternalEffects, CompatibilityDimension.FloatingPoint)] CompatibilityDimension dimension)
    => Assert.That(CompatibilityContract.Of(level).Keeps(dimension), Is.True);

  [TestCase(CompatibilityLevel.Semantic, false)]
  [TestCase(CompatibilityLevel.Hardware, true)]
  [TestCase(CompatibilityLevel.Timing, true)]
  public void AccessWidths_AreKeptFromHardwareOn(CompatibilityLevel level, bool kept)
    => Assert.That(CompatibilityContract.Of(level).Keeps(CompatibilityDimension.AccessWidths), Is.EqualTo(kept));

  [TestCase(CompatibilityLevel.Semantic, false)]
  [TestCase(CompatibilityLevel.Hardware, false)]
  [TestCase(CompatibilityLevel.Timing, true)]
  public void Timing_IsKeptOnlyByTiming(CompatibilityLevel level, bool kept)
    => Assert.That(CompatibilityContract.Of(level).Keeps(CompatibilityDimension.Timing), Is.EqualTo(kept));

  [Test]
  public void Kept_ListsTheDimensionsInTheirOrder() {
    Assert.That(CompatibilityContract.Semantic.Kept, Is.EqualTo(new[] {
      CompatibilityDimension.Results, CompatibilityDimension.Traps, CompatibilityDimension.MemoryAtEffects, CompatibilityDimension.ExternalEffects, CompatibilityDimension.FloatingPoint
    }));
    Assert.That(CompatibilityContract.Timing.Kept, Is.EqualTo(Enum.GetValues<CompatibilityDimension>()));
  }

  [Test]
  public void TheLevelsAreSingletons() {
    Assert.That(CompatibilityContract.Of(CompatibilityLevel.Semantic), Is.SameAs(CompatibilityContract.Semantic));
    Assert.That(CompatibilityContract.Of(CompatibilityLevel.Hardware), Is.SameAs(CompatibilityContract.Hardware));
    Assert.That(CompatibilityContract.Of(CompatibilityLevel.Timing), Is.SameAs(CompatibilityContract.Timing));
    Assert.That(CompatibilityContract.Default, Is.SameAs(CompatibilityContract.Semantic));
  }

  [Test]
  public void AnUndefinedLevel_IsRefused()
    => Assert.That(() => CompatibilityContract.Of((CompatibilityLevel)7), Throws.TypeOf<ArgumentOutOfRangeException>());

  [TestCase("semantic", CompatibilityLevel.Semantic)]
  [TestCase("hardware", CompatibilityLevel.Hardware)]
  [TestCase("timing", CompatibilityLevel.Timing)]
  public void Named_FindsTheLevelByItsName(string name, CompatibilityLevel level) {
    Assert.That(CompatibilityContract.Named(name)!.Level, Is.EqualTo(level));
    Assert.That(CompatibilityContract.Of(level).Name, Is.EqualTo(name));
    Assert.That(CompatibilityContract.Of(level).ToString(), Is.EqualTo(name));
  }

  [TestCase("")]
  [TestCase("Semantic")]
  [TestCase("hw")]
  [TestCase("hardware ")]
  public void Named_KnowsNoOtherName(string name) => Assert.That(CompatibilityContract.Named(name), Is.Null);

  [Test]
  public void Names_AreTheLevelsInTheirOrder() => Assert.That(CompatibilityContract.Names, Is.EqualTo(new[] { "semantic", "hardware", "timing" }));

  [TestCase(CompatibilityDimension.Results, "the return values and the output")]
  [TestCase(CompatibilityDimension.Traps, "the kind and the order of every trap")]
  [TestCase(CompatibilityDimension.MemoryAtEffects, "the contents of memory at every effect")]
  [TestCase(CompatibilityDimension.ExternalEffects, "every external effect and its order")]
  [TestCase(CompatibilityDimension.AccessWidths, "the width of every memory access")]
  [TestCase(CompatibilityDimension.Timing, "the timing of every instruction")]
  [TestCase(CompatibilityDimension.FloatingPoint, "floating-point results within their tolerance")]
  public void Describe_SaysWhatADimensionKeeps(CompatibilityDimension dimension, string words) => Assert.That(CompatibilityContract.Describe(dimension), Is.EqualTo(words));

  [Test]
  public void AnUndefinedDimension_HasNoWords()
    => Assert.That(() => CompatibilityContract.Describe((CompatibilityDimension)99), Throws.TypeOf<ArgumentOutOfRangeException>());

  [Test]
  public void OnlyTiming_IsReserved()
    => Assert.That(Enum.GetValues<CompatibilityLevel>().Where(level => CompatibilityContract.Of(level).IsReserved), Is.EqualTo(new[] { CompatibilityLevel.Timing }));

  /// <summary>The contract carries the floating-point profile of ADR 0005, accurate unless said, beside its level.</summary>
  [Test]
  public void TheFloatingPointProfile_IsAccurateUnlessSaid() {
    Assert.That(Enum.GetValues<CompatibilityLevel>().Select(level => CompatibilityContract.Of(level).Float), Has.All.EqualTo(FloatMode.Accurate));
    var strict = CompatibilityContract.Hardware with { Float = FloatMode.Strict };
    Assert.That((strict.Level, strict.Float, strict.Name), Is.EqualTo((CompatibilityLevel.Hardware, FloatMode.Strict, "hardware")));
    Assert.That(strict.Kept, Is.EqualTo(CompatibilityContract.Hardware.Kept));
    Assert.That(strict, Is.Not.EqualTo(CompatibilityContract.Hardware));
  }

  [TestCase(CompatibilityDimension.Results, "results")]
  [TestCase(CompatibilityDimension.MemoryAtEffects, "memoryAtEffects")]
  [TestCase(CompatibilityDimension.AccessWidths, "accessWidths")]
  [TestCase(CompatibilityDimension.FloatingPoint, "floatingPoint")]
  public void NameOf_IsTheDimensionInCamelCase(CompatibilityDimension dimension, string name) => Assert.That(CompatibilityContract.NameOf(dimension), Is.EqualTo(name));

}
