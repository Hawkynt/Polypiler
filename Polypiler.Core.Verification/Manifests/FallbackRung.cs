using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Verification.Manifests;

/// <summary>
/// How a function of the output keeps the behaviour of its source: the rungs of the fallback ladder,
/// from the strongest to the weakest (#2241, ADR 0301). Each rung is reported as itself: an emulated
/// or interpreted function never counts as native, recovered or synthesized.
/// </summary>
public enum FallbackRung {

  /// <summary>The target computes every operation of the function itself.</summary>
  Native,

  /// <summary>The function was lifted from compiled machine code and its structure recovered.</summary>
  Recovered,

  /// <summary>The function uses an implementation legalization bound from Polypiler's runtime library, written in IR over operations the target has.</summary>
  Synthesized,

  /// <summary>The function runs on an emulation of what the target lacks, such as a byte-addressable virtual memory.</summary>
  Emulated,

  /// <summary>The function runs in an interpreter embedded in the output.</summary>
  Interpreted

}

/// <summary>
/// How strongly a check establishes that the two sides of a boundary of the verification chain agree,
/// from the weakest to the strongest (#2239, <c>docs/quality/VERIFICATION.md</c>).
/// </summary>
public enum EvidenceClass {

  /// <summary>The sides agree on a finite set of inputs.</summary>
  Tested,

  /// <summary>The sides agree on every input within a stated bound.</summary>
  BoundedChecked,

  /// <summary>The sides agree on every input, by a complete proof.</summary>
  Proved

}

/// <summary>The names the manifest and the capability report give the rungs and the evidence classes.</summary>
public static class EvidenceNames {

  /// <summary>The name of a rung: <c>native</c>, <c>recovered</c>, <c>synthesized</c>, <c>emulated</c> or <c>interpreted</c>.</summary>
  /// <param name="rung">The rung.</param>
  public static string Name(FallbackRung rung) => rung switch {
    FallbackRung.Native => "native",
    FallbackRung.Recovered => "recovered",
    FallbackRung.Synthesized => "synthesized",
    FallbackRung.Emulated => "emulated",
    FallbackRung.Interpreted => "interpreted",
    _ => throw new ArgumentOutOfRangeException(nameof(rung), rung, "no rung")
  };

  /// <summary>The name of an evidence class: <c>tested</c>, <c>bounded-checked</c> or <c>proved</c>.</summary>
  /// <param name="evidence">The class.</param>
  public static string Name(EvidenceClass evidence) => evidence switch {
    EvidenceClass.Tested => "tested",
    EvidenceClass.BoundedChecked => "bounded-checked",
    EvidenceClass.Proved => "proved",
    _ => throw new ArgumentOutOfRangeException(nameof(evidence), evidence, "no evidence class")
  };

  /// <summary>The rung a name names.</summary>
  /// <param name="name">The name.</param>
  /// <param name="rung">The rung; <see cref="FallbackRung.Native"/> when the name is none.</param>
  /// <returns>Whether the name is a rung's.</returns>
  public static bool TryParse(string? name, out FallbackRung rung) {
    foreach (var candidate in Enum.GetValues<FallbackRung>())
      if (Name(candidate) == name) {
        rung = candidate;
        return true;
      }

    rung = FallbackRung.Native;
    return false;
  }

  /// <summary>The evidence class a name names.</summary>
  /// <param name="name">The name.</param>
  /// <param name="evidence">The class; <see cref="EvidenceClass.Tested"/> when the name is none.</param>
  /// <returns>Whether the name is a class's.</returns>
  public static bool TryParse(string? name, out EvidenceClass evidence) {
    foreach (var candidate in Enum.GetValues<EvidenceClass>())
      if (Name(candidate) == name) {
        evidence = candidate;
        return true;
      }

    evidence = EvidenceClass.Tested;
    return false;
  }

  /// <summary>The weakest rung of several: the one furthest down the ladder, so that one emulated function makes the whole emulated.</summary>
  /// <param name="rungs">The rungs.</param>
  /// <returns>The weakest, or <see langword="null"/> for none.</returns>
  public static FallbackRung? Weakest(IEnumerable<FallbackRung> rungs) {
    ArgumentNullException.ThrowIfNull(rungs);
    return rungs.Select(rung => (FallbackRung?)rung).Max();
  }

  /// <summary>The weakest class of several: a translation is only as strong as its weakest boundary.</summary>
  /// <param name="classes">The classes.</param>
  /// <returns>The weakest, or <see langword="null"/> for none.</returns>
  public static EvidenceClass? Weakest(IEnumerable<EvidenceClass> classes) {
    ArgumentNullException.ThrowIfNull(classes);
    return classes.Select(evidence => (EvidenceClass?)evidence).Min();
  }

}
