using System;

namespace Polypiler.Tooling.Sbom;

/// <summary>What a component of a generated package is.</summary>
public enum ComponentKind {

  /// <summary>A source file the package is translated from.</summary>
  Source,

  /// <summary>A runtime helper the compiler emits into the package.</summary>
  Helper,

  /// <summary>A native library the package needs.</summary>
  NativeLibrary,

  /// <summary>A model asset, such as network weights.</summary>
  Model,

  /// <summary>A tool the package is built or run with.</summary>
  Tool

}

/// <summary>Where a component was taken from upstream.</summary>
/// <param name="Repository">The repository, <c>owner/name</c> on GitHub.</param>
/// <param name="Commit">The full commit SHA.</param>
/// <param name="Path">The path of the file in the repository, with <c>/</c> separators.</param>
public sealed record ComponentOrigin(string Repository, string Commit, string Path) {

  /// <summary>The owner, the part of <see cref="Repository"/> before the <c>/</c>.</summary>
  public string Owner => this.Repository[..this.Repository.IndexOf('/', StringComparison.Ordinal)];

  /// <summary>The repository's own name, the part of <see cref="Repository"/> after the <c>/</c>.</summary>
  public string Name => this.Repository[(this.Repository.IndexOf('/', StringComparison.Ordinal) + 1)..];

}

/// <summary>One thing a generated package is made from.</summary>
/// <param name="Name">The name: the path of a source file, the symbol of a helper, the name of a library or model.</param>
/// <param name="Version">The version, or the commit for a pinned source.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Licence">Its licence as an SPDX expression, or <see cref="NoAssertion"/>.</param>
/// <param name="Origin">Where it came from upstream, or <see langword="null"/>.</param>
/// <param name="Sha256">The SHA-256 of its bytes, lower-case hexadecimal, or <see langword="null"/> when unknown.</param>
/// <param name="Redistributed">Whether the package ships it; a referenced component - a system library, user-provided weights - is listed but not shipped.</param>
public sealed record Component(string Name, string Version, ComponentKind Kind, string Licence, ComponentOrigin? Origin, string? Sha256, bool Redistributed) {

  /// <summary>The SPDX value for a licence nobody has asserted.</summary>
  public const string NoAssertion = "NOASSERTION";

  /// <summary>The reference that names the component inside the SBOM: <c>name@version</c>.</summary>
  public string BomRef => $"{this.Name}@{this.Version}";

}
