using System;
using System.Collections.Immutable;

namespace Polypiler.Catalog.Import;

/// <summary>What a family descriptor may take from the files it names; bounded by each file's licence.</summary>
[Flags]
public enum TakeParts {

  /// <summary>Nothing.</summary>
  None = 0,

  /// <summary>ID, title, aliases, tags, summary, exports and variants, all written by the descriptor's author.</summary>
  Identity = 1,

  /// <summary>Vectors obtained by running the file or from a publication.</summary>
  Vectors = 2,

  /// <summary>The file itself as translatable source: the document lists it as a <c>source</c> artefact.</summary>
  Source = 4

}

/// <summary>What happens when an entry's ID is already defined by another family.</summary>
public enum MergeMode {

  /// <summary>It is an error.</summary>
  None,

  /// <summary>This file is added to the existing entry's alternates; its vectors are appended.</summary>
  Alternate,

  /// <summary>This file becomes the source; the previous source moves to the alternates.</summary>
  Source

}

/// <summary>The spec status an imported entry is written with.</summary>
public enum EntryStatus {

  /// <summary><c>draft</c>.</summary>
  Draft,

  /// <summary><c>normative</c>: needs a vector of origin <c>published</c> or <c>independent</c>.</summary>
  Normative

}

/// <summary>What a vector block does when one of its values differs from another block's value for the same input.</summary>
public enum MismatchPolicy {

  /// <summary>The entry is refused with <c>PLY0905</c>.</summary>
  Fail,

  /// <summary>The upstream value is dropped, the entry is written as a draft and the log records the difference.</summary>
  Demote

}

/// <summary>One input and its expected output, typed into a descriptor from a publication.</summary>
/// <param name="Input">The input bytes.</param>
/// <param name="Output">The expected output bytes.</param>
public sealed record PublishedValue(ImmutableArray<byte> Input, ImmutableArray<byte> Output);

/// <summary>
/// Where the vectors of one export come from: one of the extractors <c>cipher-node</c>, <c>reference-run</c> or
/// <c>published</c>, with the fields that extractor reads. Fields of the other extractors are <see langword="null"/>.
/// </summary>
/// <param name="Extractor">The extractor's name.</param>
/// <param name="Export">The export the vectors call.</param>
/// <param name="Protocol">How the vectors are applied; <c>direct</c> unless the block names another registered protocol.</param>
/// <param name="OnMismatch">What a difference from another block does.</param>
public sealed record VectorBlock(string Extractor, string Export, string Protocol, MismatchPolicy OnMismatch) {

  /// <summary><c>cipher-node</c>: the algorithm name the file registers.</summary>
  public string? Algorithm { get; init; }

  /// <summary><c>reference-run</c>: the toolchain key that runs the command.</summary>
  public string? Toolchain { get; init; }

  /// <summary><c>reference-run</c>: the arguments; <c>{input}</c> is replaced by the input in hex, <c>{root}</c> by the tree root.</summary>
  public ImmutableArray<string> Command { get; init; } = [];

  /// <summary><c>reference-run</c>: the inputs, one run each.</summary>
  public ImmutableArray<ImmutableArray<byte>> Inputs { get; init; } = [];

  /// <summary><c>reference-run</c>: whether the command runs the upstream code or an independent implementation.</summary>
  public VectorOrigin Implementation { get; init; } = VectorOrigin.Independent;

  /// <summary><c>published</c>: the document and section the values come from.</summary>
  public string? Reference { get; init; }

  /// <summary><c>published</c>: the values.</summary>
  public ImmutableArray<PublishedValue> Values { get; init; } = [];

  /// <summary>Whether the block's values come from the upstream code.</summary>
  public bool IsUpstream => this.Extractor == CipherNodeExtractor.ExtractorName || (this.Extractor == ReferenceRunExtractor.ExtractorName && this.Implementation == VectorOrigin.Upstream);

}

/// <summary>An obligation as a catalogue document writes it.</summary>
/// <param name="Kind">The kind, <c>notice</c>, <c>output-licence</c>, ….</param>
/// <param name="Text">What it asks.</param>
/// <param name="AppliesTo">What it applies to.</param>
public sealed record DocumentObligation(string Kind, string Text, string AppliesTo);

/// <summary>One entry of a family: a file of the family's repository and the catalogue ID it becomes.</summary>
/// <param name="Id">The catalogue ID.</param>
/// <param name="Title">The title.</param>
/// <param name="Aliases">Further lookup keys.</param>
/// <param name="Tags">Search facets.</param>
/// <param name="Summary">One sentence.</param>
/// <param name="Path">The file, relative to the repository root, with <c>/</c> separators.</param>
/// <param name="Language">The language of the file, <c>javascript</c>.</param>
/// <param name="Profile">The source profile, or <see langword="null"/>.</param>
/// <param name="Exports">The callables.</param>
/// <param name="Variants">The variants.</param>
/// <param name="Determinism">The determinism as the document writes it.</param>
/// <param name="Exactness">The exactness as the document writes it: <c>exact</c> or <c>tolerance</c>.</param>
/// <param name="Obligations">The obligations the descriptor adds.</param>
/// <param name="Merge">What an existing ID of another family does.</param>
/// <param name="Status">The status the document is written with.</param>
/// <param name="Vectors">The vector blocks, in descriptor order.</param>
/// <param name="Requires">The <c>TYPES.</c> and <c>INTRINSICS.</c> documents a translation needs.</param>
public sealed record FamilyEntry(
  AlgorithmId Id, string Title, ImmutableArray<string> Aliases, ImmutableArray<string> Tags, string Summary, string Path, string Language, string? Profile,
  ImmutableArray<Export> Exports, ImmutableArray<Variant> Variants, string Determinism, string Exactness, ImmutableArray<DocumentObligation> Obligations,
  MergeMode Merge, EntryStatus Status, ImmutableArray<VectorBlock> Vectors, ImmutableArray<string> Requires);

/// <summary>A reviewed family descriptor (#600): which files of one repository become which catalogue entries, and what may be taken from them.</summary>
/// <param name="File">The descriptor file as given, with <c>/</c> separators.</param>
/// <param name="Family">The family's name.</param>
/// <param name="Repository">The repository, <c>owner/name</c>.</param>
/// <param name="Issue">The backlog ID or issue that owns the family; the documents' <c>issue</c>.</param>
/// <param name="Take">What the descriptor asks to take from every file.</param>
/// <param name="Entries">The entries, in descriptor order.</param>
public sealed record FamilyDescriptor(string File, string Family, string Repository, string Issue, TakeParts Take, ImmutableArray<FamilyEntry> Entries);
