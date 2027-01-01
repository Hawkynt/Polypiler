using System.Collections.Immutable;

namespace Polypiler.Core.Types.Features;

/// <summary>
/// One semantic feature of the object model (PRD §30.1, #150): a construct a frontend preserves and a
/// backend either hosts natively, lowers or rejects.
/// </summary>
/// <param name="Name">The name, in kebab case: <c>generic-type</c>.</param>
/// <param name="Row">The key of the row of PRD §30.1 it belongs to: <c>generics</c>.</param>
/// <param name="Semantics">The semantic information the feature needs preserved.</param>
/// <param name="Fallbacks">The alternative lowerings its lowering issue defines; empty for a feature not planned.</param>
/// <param name="Planned">Whether an issue of the backlog lowers it.</param>
/// <param name="LoweringIssue">That issue, <c>#472</c>, or <see langword="null"/> for a feature not planned.</param>
public sealed record FeatureDescriptor(
  string Name,
  string Row,
  ImmutableArray<string> Semantics,
  ImmutableArray<string> Fallbacks,
  bool Planned,
  string? LoweringIssue);
