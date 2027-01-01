using System;
using System.Buffers.Binary;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Core.BinaryFormats.Mos6502;

/// <summary>
/// A Commodore PRG file as a 6502 image (#1024): a little-endian 16-bit load address, then the bytes.
/// The payload is bytes; BASIC lines inside it are not interpreted here. A profile that states a load
/// address must state the header's.
/// </summary>
public static class PrgImageLoader {

  /// <summary>Loads a PRG file.</summary>
  /// <param name="content">The bytes of the file, header included.</param>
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
    if (content.Length < 2)
      return Mos6502Images.Outside("PRG header truncated", sink);

    var start = BinaryPrimitives.ReadUInt16LittleEndian(content.Span);
    if (profile.LoadAddress is { } stated && stated != start) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.PrgAddressMismatch, null, start.ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
        stated.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
      return null;
    }
    return Mos6502Images.Contiguous(start, content[2..], source, profile, sink);
  }

}
