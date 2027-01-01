using System;

namespace Polypiler.Core.Types.Features;

/// <summary>
/// The diagnostics of the shared semantic feature registry (#150), and the one factory frontends call
/// for a construct that needs an object-model contract. The block <c>PLY0700</c>–<c>PLY0799</c> is
/// allocated in <c>spec/diagnostics.yaml</c>: 0700–0710 contracts and runtime, 0711–0739 lowering
/// rules, 0740–0749 reverse recognition, 0750–0769 target profiles, 0770–0799 reserved.
/// </summary>
public static class FeatureDiagnostics {

  /// <summary><c>PLY0700</c>: a registry file that cannot be read or breaks a rule of the registry.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Invalid = new("PLY0700", DiagnosticSeverity.Error, ExitCode.UsageError, "feature registry '{0}': {1}", "objects.registry.invalid");

  /// <summary><c>PLY0701</c>: a name that is no feature of the registry, with the nearest one when there is one.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unknown = new("PLY0701", DiagnosticSeverity.Error, ExitCode.InternalError, "unknown object-model feature '{0}'{1}", "objects.registry.unknown");

  /// <summary><c>PLY0703</c>: a construct of the source that needs the contract of a feature, which is not there yet.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NeedsContractDescriptor = new("PLY0703", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{1} needs the object-model contract '{0}'", "objects.contract.needed");

  /// <summary>
  /// The diagnostic of a construct that needs the contract of a feature: <c>PLY0703</c> for a feature
  /// of the registry, <c>PLY0701</c> for a name that is none, so that a misspelt contract never reaches
  /// a user as if it were one.
  /// </summary>
  /// <param name="registry">The registry the name is looked up in.</param>
  /// <param name="feature">The name of the feature.</param>
  /// <param name="at">The construct in the source.</param>
  /// <param name="detail">What the construct is, as the frontend names it.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic NeedsContract(this FeatureRegistry registry, string feature, SourceRange at, string detail) {
    ArgumentNullException.ThrowIfNull(registry);
    ArgumentNullException.ThrowIfNull(feature);
    ArgumentNullException.ThrowIfNull(detail);
    return registry.TryGet(feature, out _)
      ? Diagnostic.Create(NeedsContractDescriptor, at, feature, detail)
      : UnknownFeature(registry, feature, at);
  }

  /// <summary>The <c>PLY0701</c> of a name, with the suggestion of <see cref="FeatureRegistry.Suggest"/> when it answers.</summary>
  /// <param name="registry">The registry the name was looked up in.</param>
  /// <param name="feature">The name.</param>
  /// <param name="at">Where the name was used, or <see langword="null"/>.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic UnknownFeature(this FeatureRegistry registry, string feature, SourceRange? at = null) {
    ArgumentNullException.ThrowIfNull(registry);
    ArgumentNullException.ThrowIfNull(feature);
    var suggestion = registry.Suggest(feature);
    return Diagnostic.Create(Unknown, at, feature, suggestion is null ? "" : $"; did you mean '{suggestion}'?");
  }

}
