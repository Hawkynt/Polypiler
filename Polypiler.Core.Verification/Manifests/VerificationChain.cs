using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Verification.Manifests;

/// <summary>
/// The boundaries of the verification chain (#2239, <c>docs/quality/VERIFICATION.md</c>), each with the
/// check that runs today and the evidence class it gives, and the boundaries a translation crosses. The
/// table is the one of the document, which a test holds it to, so the manifest cannot claim a class the
/// document does not name; a check an issue only plans gives nothing here.
/// </summary>
public static class VerificationChain {

  /// <summary>The source against the imported IR.</summary>
  public const string InputImported = "input-imported";

  /// <summary>Each recognized operation of lifted code against the code it replaces.</summary>
  public const string ImportedRecovered = "imported-recovered";

  /// <summary>The optimized IR against the IR before the optimizer.</summary>
  public const string RecoveredOptimized = "recovered-optimized";

  /// <summary>An operation against the helper call legalization makes of it.</summary>
  public const string OptimizedLegalized = "optimized-legalized";

  /// <summary>The generated file under its toolchain against the legalized IR.</summary>
  public const string LegalizedArtefact = "legalized-artefact";

  /// <summary>The source's own harness and vectors against the artefact.</summary>
  public const string EndToEnd = "end-to-end";

  /// <summary>Every boundary, in the order of the chain, with its check and class.</summary>
  public static IReadOnlyList<ManifestBoundary> Boundaries { get; } = [
    new(InputImported, "the differential tests of each frontend and the instruction-semantics vectors", EvidenceClass.Tested, null),
    new(ImportedRecovered, "the proof obligation of each recognition rule (ExhaustiveProver, SmtBitvectorProver)", EvidenceClass.Proved, null),
    new(RecoveredOptimized, "RecognitionFixtureTests", EvidenceClass.BoundedChecked, "every input of 8 and 16 bits; edges and 10 000 random tuples of wider ones"),
    new(OptimizedLegalized, "HelperHarness, the helper tests and the reference vectors of spec/intrinsics", EvidenceClass.Tested, null),
    new(LegalizedArtefact, "the backend tests that build and run each output with the profile's toolchain", EvidenceClass.Tested, null),
    new(EndToEnd, "layer-corpus and the acceptance scenarios tagged @translation", EvidenceClass.Tested, null)
  ];

  /// <summary>
  /// The boundaries a translation crossed, in the order of the chain: the recovery of lifted code only
  /// where the input was machine code, the optimizer only where it changed something, every other
  /// boundary always.
  /// </summary>
  /// <param name="recovered">Whether the module was lifted from machine code.</param>
  /// <param name="optimized">Whether the optimizer applied at least one rule or pass.</param>
  /// <returns>The entries for the manifest's <c>chain</c>.</returns>
  public static IReadOnlyList<ManifestBoundary> Crossed(bool recovered, bool optimized)
    => [.. Boundaries.Where(boundary => boundary.Boundary switch {
      ImportedRecovered => recovered,
      RecoveredOptimized => optimized,
      _ => true
    })];

  /// <summary>The boundary of a name, as <see cref="Boundaries"/> lists it.</summary>
  /// <param name="name">The name, for example <c>end-to-end</c>.</param>
  /// <returns>The boundary.</returns>
  /// <exception cref="ArgumentException">The name is no boundary's.</exception>
  public static ManifestBoundary Of(string name)
    => Boundaries.FirstOrDefault(boundary => boundary.Boundary == name) ?? throw new ArgumentException($"'{name}' is no boundary of the verification chain", nameof(name));

}
