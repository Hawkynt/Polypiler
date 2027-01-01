using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Core.BinaryFormats.Mos6502;

/// <summary>
/// An assembler listing as a 6502 image (#1024), in the layout <c>ca65 -l</c> of cc65 2.18 prints:
/// columns 1–6 the address in six hex digits, column 7 <c>r</c> where the address is relocatable,
/// column 9 the file level, columns 12–22 up to four bytes in hex, then from column 25 the source text.
/// The hex columns are authoritative; the text is never parsed, only kept as the source text of the
/// line's first address.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The four header lines <c>ca65</c> writes before the first record, and blank lines there, are skipped.</item>
/// <item>A relocatable line is refused when it carries bytes; <c>ca65</c> marks the lines before an <c>.org</c> relocatable, and those carry none.</item>
/// <item><c>xx</c> is a byte that <c>.res</c> reserved without a value: no byte, so the image has a gap there.</item>
/// <item>Data longer than four bytes continues on lines with no text. Bytes beyond the assembler's <c>.listbytes</c> limit are not listed and so are not in the image.</item>
/// <item>Addresses that are not consecutive start a new segment.</item>
/// </list>
/// </remarks>
public static partial class ListingLoader {

  /// <summary>Loads a listing.</summary>
  /// <param name="content">The bytes of the listing, ASCII.</param>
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

    var bytes = new SortedDictionary<ushort, (byte Value, int Line)>();
    var text = ImmutableDictionary.CreateBuilder<ushort, string>();
    var lines = Encoding.ASCII.GetString(content.Span).Split('\n');
    var inHeader = true;
    for (var index = 0; index < lines.Length; ++index) {
      var line = lines[index].TrimEnd('\r');
      var number = index + 1;
      var record = Record().Match(line);
      if (!record.Success) {
        if (inHeader && IsHeader(line) || line.Length == 0)
          continue;
        return Refuse(number, "not a line of a ca65 listing", sink);
      }

      inHeader = false;
      var after = line.Length > 22 ? line[22..Math.Min(line.Length, 24)] : "";
      if (after.Trim().Length > 0)
        return Refuse(number, "the hex columns hold more than four bytes", sink);

      var tokens = line.Length > 11 ? line[11..Math.Min(line.Length, 22)].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
      if (tokens.Length == 0)
        continue;
      if (record.Groups["relocatable"].Value == "r")
        return Refuse(number, $"relocatable address {record.Groups["address"].Value}r; assemble with an absolute .org", sink);

      var address = ulong.Parse(record.Groups["address"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      for (var offset = 0; offset < tokens.Length; ++offset) {
        var token = tokens[offset];
        var at = address + (ulong)offset;
        if (token == "xx")
          continue;
        if (!HexByte().IsMatch(token))
          return Refuse(number, $"'{token}' is not a hex byte", sink);
        if (at > 0xFFFF)
          return Mos6502Images.Outside($"listing line {number}: address {MachineProfiles.Hex(at)} lies outside the 16-bit address space", sink);
        if (bytes.TryGetValue((ushort)at, out var earlier))
          return Refuse(number, $"address {MachineProfiles.Hex(at)} is already filled by line {earlier.Line}", sink);
        bytes.Add((ushort)at, (byte.Parse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture), number));
      }

      var statement = line.Length > 24 ? Space().Replace(line[24..], " ").Trim() : "";
      if (statement.Length > 0 && address <= 0xFFFF)
        text[(ushort)address] = statement;
    }

    return Mos6502Images.Finish(profile, Segments(bytes, source), sink, text.ToImmutable());
  }

  private static bool IsHeader(string line)
    => line.StartsWith("ca65 ", StringComparison.Ordinal) || line.StartsWith("Main file", StringComparison.Ordinal) || line.StartsWith("Current file", StringComparison.Ordinal);

  private static ImmutableArray<ImageSegment> Segments(SortedDictionary<ushort, (byte Value, int Line)> bytes, SourceArtifact source) {
    var segments = ImmutableArray.CreateBuilder<ImageSegment>();
    var run = new List<byte>();
    var start = 0;
    var previous = -2;
    foreach (var (address, (value, _)) in bytes) {
      if (address != previous + 1 && run.Count > 0) {
        segments.Add(new((ushort)start, run.ToArray(), source));
        run.Clear();
      }
      if (run.Count == 0)
        start = address;
      run.Add(value);
      previous = address;
    }
    if (run.Count > 0)
      segments.Add(new((ushort)start, run.ToArray(), source));
    return segments.ToImmutable();
  }

  private static MachineImage? Refuse(int line, string problem, IDiagnosticSink sink) {
    sink.Report(Diagnostic.Create(Mos6502Diagnostics.InvalidListing, null, line, problem));
    return null;
  }

  [GeneratedRegex("^(?<address>[0-9A-F]{6})(?<relocatable>[r ]) [0-9 ](  |$)")]
  private static partial Regex Record();

  [GeneratedRegex("^[0-9A-Fa-f]{2}$")]
  private static partial Regex HexByte();

  [GeneratedRegex(@"\s+")]
  private static partial Regex Space();

}
