using System;
using System.Collections.Immutable;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Catalog;

/// <summary>Where an implementation lives: a repository at a commit, a file in it, its language and source profile.</summary>
/// <param name="Repository">The repository, <c>owner/name</c>.</param>
/// <param name="Commit">The full commit SHA.</param>
/// <param name="Path">The file, relative to the repository root.</param>
/// <param name="Language">The language, as the spec document names it.</param>
/// <param name="Profile">The source profile handed to the frontend, or <see langword="null"/>.</param>
public sealed record SourceArtifact(string Repository, string Commit, string Path, string Language, string? Profile);

/// <summary>A callable an entry exports.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Signature">Its signature, <c>(bytes: u8[]) -> u32</c>.</param>
public sealed record Export(string Name, string Signature);

/// <summary>A named parameterization of an algorithm.</summary>
/// <param name="Name">The name.</param>
/// <param name="Parameters">The parameters, sorted ordinally by name.</param>
public sealed record Variant(string Name, ImmutableSortedDictionary<string, string> Parameters);

/// <summary>Where a vector's expected value comes from.</summary>
public enum VectorOrigin {

  /// <summary>From the upstream source's own tests.</summary>
  Upstream,

  /// <summary>From a published document: a standard, an RFC, a paper.</summary>
  Published,

  /// <summary>From an independent implementation run outside Polypiler.</summary>
  Independent

}

/// <summary>One input and its expected output; the bytes are kept exactly as written.</summary>
/// <param name="Export">The export it calls.</param>
/// <param name="Input">The input bytes; may be empty.</param>
/// <param name="Output">The expected output bytes.</param>
/// <param name="Origin">Where the expected value comes from.</param>
/// <param name="Reference">The document or run it was taken from.</param>
public sealed record TestVector(string Export, ReadOnlyMemory<byte> Input, ReadOnlyMemory<byte> Output, VectorOrigin Origin, string Reference);

/// <summary>Vectors kept in a <c>*.vectors.json</c> file (#39) whose <c>fixture</c> is <c>catalog.&lt;id&gt;</c>.</summary>
/// <param name="Export">The export they call.</param>
/// <param name="File">The file, relative to the catalogue directory, with <c>/</c> separators.</param>
/// <param name="Origin">Where the expected values come from.</param>
/// <param name="Reference">The document or run they were taken from.</param>
public sealed record VectorSet(string Export, string File, VectorOrigin Origin, string Reference);

/// <summary>Whether an algorithm gives the same output for the same input.</summary>
public enum Determinism {

  /// <summary>Always.</summary>
  Deterministic,

  /// <summary>For the same seed.</summary>
  Seeded,

  /// <summary>Not necessarily.</summary>
  Nondeterministic

}

/// <summary>How outputs are compared.</summary>
public enum Exactness {

  /// <summary>Byte for byte.</summary>
  Exact,

  /// <summary>Within a stated tolerance.</summary>
  Tolerance

}

/// <summary>What a generated package may redistribute of an entry.</summary>
public enum Redistribution {

  /// <summary>Freely.</summary>
  Allowed,

  /// <summary>With the obligations of the entry.</summary>
  NoticeRequired,

  /// <summary>Nothing.</summary>
  Blocked

}

/// <summary>The kind of an obligation that travels with every artefact derived from an entry.</summary>
public enum ObligationKind {

  /// <summary>Keep a licence notice.</summary>
  Notice,

  /// <summary>Credit the authors.</summary>
  Attribution,

  /// <summary>Offer the corresponding source.</summary>
  SourceOffer,

  /// <summary>Do not redistribute.</summary>
  NoRedistribution,

  /// <summary>Use for research only.</summary>
  ResearchOnly

}

/// <summary>An obligation of an entry.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">What it asks.</param>
/// <param name="AppliesTo">What it applies to, <c>all</c> or an artefact kind.</param>
public sealed record LicenceObligation(ObligationKind Kind, string Text, string AppliesTo);

/// <summary>
/// What the licence policy lets the catalogue do with an entry's source. It is computed from the licence, never
/// stored or set by a caller.
/// </summary>
public enum SourceUse {

  /// <summary>The source may be translated into artefacts that are distributed.</summary>
  Translate,

  /// <summary>The source may be read and run out of process as an oracle, never translated or copied.</summary>
  ReferenceOnly,

  /// <summary>The source may not be used.</summary>
  None

}

/// <summary>The state the gate records prove for an entry in one target.</summary>
/// <param name="Language">The target language.</param>
/// <param name="Profile">The target profile.</param>
/// <param name="State">The state.</param>
public sealed record TargetState(string Language, string Profile, GateState State);

/// <summary>One algorithm of the catalogue (PRD §5.2): its identity, pinned source, exports, variants, vectors and licence.</summary>
/// <param name="Id">The identity.</param>
/// <param name="Title">The title.</param>
/// <param name="Summary">One sentence on what it is.</param>
/// <param name="Aliases">Further lookup keys.</param>
/// <param name="Tags">Search facets.</param>
/// <param name="Source">The implementation that is translated.</param>
/// <param name="Alternates">Further implementations of the same identity, oracles only: never translated or packaged.</param>
/// <param name="Exports">The callables.</param>
/// <param name="Variants">The variants.</param>
/// <param name="Vectors">The inline vectors.</param>
/// <param name="VectorSets">The vectors kept in files, loaded by <see cref="Catalog.Vectors"/>.</param>
/// <param name="Determinism">Whether outputs repeat.</param>
/// <param name="Exactness">How outputs are compared.</param>
/// <param name="Licence">The source's SPDX expression.</param>
/// <param name="Redistribution">What a package may redistribute.</param>
/// <param name="Obligations">What travels with every derived artefact.</param>
/// <param name="SourceUse">What the licence policy lets the source be used for; computed.</param>
/// <param name="OutputLicence">The licence everything derived from the entry carries; computed.</param>
/// <param name="Targets">The proved state per target.</param>
public sealed record CatalogEntry(
  AlgorithmId Id, string Title, string Summary, ImmutableArray<string> Aliases, ImmutableArray<string> Tags,
  SourceArtifact Source, ImmutableArray<SourceArtifact> Alternates, ImmutableArray<Export> Exports, ImmutableArray<Variant> Variants,
  ImmutableArray<TestVector> Vectors, ImmutableArray<VectorSet> VectorSets, Determinism Determinism, Exactness Exactness,
  string Licence, Redistribution Redistribution, ImmutableArray<LicenceObligation> Obligations, SourceUse SourceUse,
  string OutputLicence, ImmutableArray<TargetState> Targets) {

  /// <summary>Whether a package may redistribute anything of the entry.</summary>
  public bool Redistributable => this.Redistribution != Redistribution.Blocked;

}
