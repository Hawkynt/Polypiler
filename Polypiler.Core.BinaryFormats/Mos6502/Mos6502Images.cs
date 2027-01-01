using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Core.BinaryFormats.Mos6502;

/// <summary>What the three 6502 loaders share: the checks of the profile and of the finished image.</summary>
internal static partial class Mos6502Images {

  /// <summary>Whether the profile can load a 6502 image; otherwise reports <c>PLY3400</c>.</summary>
  public static bool Accepts(MachineProfile profile, IDiagnosticSink sink) {
    var problem = profile.Cpu != MachineProfiles.Mos6502 ? $"cpu '{profile.Cpu}' is not {MachineProfiles.Mos6502}"
      : profile.EntryPoints.IsEmpty ? "entryPoints must not be empty"
      : null;
    if (problem is null)
      return true;

    sink.Report(Diagnostic.Create(Mos6502Diagnostics.InvalidProfile, null, profile.Id, problem));
    return false;
  }

  /// <summary>A container format the loaders refuse, recognised by its start, or <see langword="null"/>.</summary>
  public static string? Container(ReadOnlySpan<byte> content) {
    if (content.StartsWith("\u0001\u0000o65"u8))
      return "o65";
    var end = content.IndexOfAny((byte)'\n', (byte)'\r');
    var first = Encoding.ASCII.GetString(end < 0 ? content : content[..end]);
    return IntelHex().IsMatch(first) ? "Intel HEX" : SRecord().IsMatch(first) ? "Motorola S-record" : null;
  }

  /// <summary>Reports <c>PLY3404</c> when the content is a container the loaders refuse.</summary>
  public static bool IsContainer(ReadOnlySpan<byte> content, IDiagnosticSink sink) {
    if (Container(content) is not { } format)
      return false;
    sink.Report(Diagnostic.Create(Mos6502Diagnostics.UnsupportedContainer, null, format));
    return true;
  }

  /// <summary>The image of bytes at one address, or <see langword="null"/> when they are none or leave the address space.</summary>
  public static MachineImage? Contiguous(ulong start, ReadOnlyMemory<byte> bytes, SourceArtifact source, MachineProfile profile, IDiagnosticSink sink) {
    if (bytes.IsEmpty)
      return Outside("image is empty", sink);
    var end = start + (ulong)bytes.Length - 1;
    if (end > 0xFFFF)
      return Outside($"image end {MachineProfiles.Hex(end)} lies outside the 16-bit address space", sink);
    return Finish(profile, [new((ushort)start, bytes, source)], sink);
  }

  /// <summary>The image of segments, once every entry point lies in one of them.</summary>
  public static MachineImage? Finish(MachineProfile profile, ImmutableArray<ImageSegment> segments, IDiagnosticSink sink, ImmutableDictionary<ushort, string>? text = null) {
    if (segments.IsEmpty)
      return Outside("image is empty", sink);
    var stray = profile.EntryPoints.FirstOrDefault(entry => !segments.Any(segment => segment.Contains(entry.Address)));
    if (stray is not null)
      return Outside($"entry point '{stray.Name}' {MachineProfiles.Hex(stray.Address)} lies outside the image", sink);
    return new(profile, segments) { SourceText = text ?? ImmutableDictionary<ushort, string>.Empty };
  }

  /// <summary>Reports <c>PLY3402</c>.</summary>
  public static MachineImage? Outside(string problem, IDiagnosticSink sink) {
    sink.Report(Diagnostic.Create(Mos6502Diagnostics.OutsideImage, null, problem));
    return null;
  }

  [GeneratedRegex("^:[0-9A-Fa-f]{10,}$")]
  private static partial Regex IntelHex();

  [GeneratedRegex("^S[0-9][0-9A-Fa-f]{8,}$")]
  private static partial Regex SRecord();

}
