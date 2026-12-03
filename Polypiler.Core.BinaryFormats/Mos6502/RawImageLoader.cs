using System;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Core.BinaryFormats.Mos6502;

/// <summary>
/// A raw 6502 image (#1024): bytes without any structure, placed at the profile's <c>loadAddress</c>,
/// which the profile must state.
/// </summary>
public static class RawImageLoader {

  /// <summary>Loads a raw image.</summary>
  /// <param name="content">The bytes of the file.</param>
  /// <param name="source">The file.</param>
  /// <param name="profile">The machine profile.</param>
  /// <param name="sink">Where the problems go.</param>
  /// <returns>The image, or <see langword="null"/> when a problem was reported.</returns>
  /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
  public static MachineImage? Load(ReadOnlyMemory<byte> content, SourceArtifact source, MachineProfile profile, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(profile);
    ArgumentNullException.ThrowIfNull(sink);
    if (!Mos6502Images.Accepts(profile, sink) || Mos6502Images.IsContainer(content.Span, sink))
      return null;
    if (profile.LoadAddress is not { } start) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.InvalidProfile, null, profile.Id, "loadAddress is required for a raw image"));
      return null;
    }
    return Mos6502Images.Contiguous(start, content, source, profile, sink);
  }

}
