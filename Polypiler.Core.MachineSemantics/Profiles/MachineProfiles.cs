using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Polypiler.Core.MachineSemantics.Regions;

namespace Polypiler.Core.MachineSemantics.Profiles;

/// <summary>
/// Reads machine profile documents (#1024): JSON as <c>spec/schemas/machine-profile.schema.json</c>
/// describes it, with every address a string in decimal, <c>0x…</c> or <c>$…</c>, and the built-in
/// profiles <c>c64</c>, <c>mos6502-bare</c> and <c>z80-bare</c>. A malformed document is <c>PLY3400</c>, an entry point or
/// load address beyond <c>0xFFFF</c> <c>PLY3402</c>; nothing is defaulted that the document must state.
/// </summary>
public static class MachineProfiles {

  /// <summary>The CPU of the 6502 loaders.</summary>
  public const string Mos6502 = "mos6502";

  /// <summary>The IDs of the built-in profiles.</summary>
  public static IReadOnlyList<string> BuiltInIds { get; } = ["c64", "mos6502-bare", "z80-bare"];

  private static readonly string[] _properties = ["id", "cpu", "loadAddress", "entryPoints", "regions", "initial", "externals", "freeZeroPage", "ports"];

  /// <summary>Reads a built-in profile.</summary>
  /// <param name="id">The profile, one of <see cref="BuiltInIds"/>.</param>
  /// <returns>The profile.</returns>
  /// <exception cref="ArgumentException">There is no built-in profile of that ID.</exception>
  public static MachineProfile BuiltIn(string id) {
    ArgumentNullException.ThrowIfNull(id);
    if (!BuiltInIds.Contains(id, StringComparer.Ordinal))
      throw new ArgumentException($"there is no built-in machine profile '{id}' ({string.Join(", ", BuiltInIds)})", nameof(id));

    using var stream = typeof(MachineProfiles).Assembly.GetManifestResourceStream($"Polypiler.Core.MachineSemantics.Profiles.BuiltIn.{id}.machine.json")!;
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    // ProfileTests loads every built-in, so it is well formed.
    return Load(buffer.ToArray(), new DiagnosticBag())!;
  }

  /// <summary>Reads a profile document.</summary>
  /// <param name="json">The document, UTF-8.</param>
  /// <param name="sink">Where the problems go.</param>
  /// <returns>The profile, or <see langword="null"/> when a problem was reported.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="sink"/> is <see langword="null"/>.</exception>
  public static MachineProfile? Load(ReadOnlyMemory<byte> json, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(sink);
    JsonDocument document;
    try {
      document = JsonDocument.Parse(json);
    } catch (JsonException exception) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.InvalidProfile, null, "(unnamed)", "not JSON: " + exception.Message));
      return null;
    }

    using (document) {
      var reader = new Reader(document.RootElement);
      try {
        return reader.Profile();
      } catch (ProfileProblem problem) {
        sink.Report(problem.Diagnostic(reader.Id));
        return null;
      }
    }
  }

  /// <summary>
  /// An address: decimal digits, <c>0x</c> and hex digits, or <c>$</c> and hex digits, of any size up to
  /// 64 bits; the caller checks the range.
  /// </summary>
  /// <param name="text">The text.</param>
  /// <param name="address">The address.</param>
  /// <returns>Whether the text is an address.</returns>
  public static bool TryParseAddress(string? text, out ulong address) {
    address = 0;
    if (text is null)
      return false;
    if (text.StartsWith("0x", StringComparison.Ordinal) || text.StartsWith("0X", StringComparison.Ordinal))
      return text.Length > 2 && ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
    if (text.StartsWith('$'))
      return text.Length > 1 && ulong.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
    return text.Length > 0 && text.All(char.IsAsciiDigit) && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out address);
  }

  /// <summary>An address as the diagnostics write it: <c>$</c> and at least four hex digits.</summary>
  /// <param name="address">The address.</param>
  /// <returns>The text.</returns>
  public static string Hex(ulong address) => "$" + address.ToString("X4", CultureInfo.InvariantCulture);

  /// <summary>A problem of the document, with the diagnostic it is reported as.</summary>
  private sealed class ProfileProblem(string problem, bool outsideAddressSpace = false) : Exception(problem) {

    public Diagnostic Diagnostic(string id) => outsideAddressSpace
      ? Polypiler.Core.Diagnostic.Create(Mos6502Diagnostics.OutsideImage, null, this.Message)
      : Polypiler.Core.Diagnostic.Create(Mos6502Diagnostics.InvalidProfile, null, id, this.Message);

  }

  /// <summary>Reads the elements of one document, naming the path of every problem.</summary>
  private sealed class Reader(JsonElement root) {

    public string Id { get; private set; } = "(unnamed)";

    public MachineProfile Profile() {
      if (root.ValueKind != JsonValueKind.Object)
        throw new ProfileProblem("a JSON object is required");
      if (root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String && idElement.GetString()!.Length > 0)
        this.Id = idElement.GetString()!;

      var keys = Properties(root, "", _properties);
      var id = Text(Required(keys, "", "id"), "id");
      var cpu = Text(Required(keys, "", "cpu"), "cpu");
      ushort? load = keys.TryGetValue("loadAddress", out var loadElement) ? Wide(loadElement, "loadAddress", "load address") : null;
      var entries = List(Required(keys, "", "entryPoints"), "entryPoints", (element, at) => {
        var entry = Properties(element, at, "name", "address");
        return new EntryPoint(Text(Required(entry, at, "name"), at + ".name"), Wide(Required(entry, at, "address"), at + ".address", "entry point"));
      });

      var unstated = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
      var regions = List(Required(keys, "", "regions"), "regions", (element, at) => {
        var region = Properties(element, at, "name", "start", "end", "kind", "executable");
        var name = Text(Required(region, at, "name"), at + ".name");
        var start = Address(Required(region, at, "start"), at + ".start", 0xFFFF);
        var end = Address(Required(region, at, "end"), at + ".end", 0xFFFF);
        var kind = Kind(Required(region, at, "kind"), at + ".kind");
        bool executable;
        if (region.TryGetValue("executable", out var flag))
          executable = flag.ValueKind is JsonValueKind.True or JsonValueKind.False ? flag.GetBoolean() : throw new ProfileProblem($"{at}.executable: true or false is required");
        else {
          executable = false;
          if (kind == AddressKind.Ram)
            unstated.Add(name);
        }
        return new AddressRange(name, start, end, kind, executable);
      });
      var names = regions.GroupBy(region => region.Name, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
      if (names is not null)
        throw new ProfileProblem($"region '{names.Key}' is named twice");
      var problems = AddressMap.Validate(regions, 16, cpu);
      if (!problems.IsEmpty)
        throw new ProfileProblem(problems[0].Message);

      var initial = new InitialState(0xFF, null);
      if (keys.TryGetValue("initial", out var initialElement)) {
        var state = Properties(initialElement, "initial", "stackPointer", "decimal");
        var decimalFlag = state.TryGetValue("decimal", out var flag) ? flag.ValueKind switch {
          JsonValueKind.True => true,
          JsonValueKind.False => (bool?)false,
          JsonValueKind.Null => null,
          _ => throw new ProfileProblem("initial.decimal: true, false or null is required")
        } : null;
        initial = new((byte)Address(Required(state, "initial", "stackPointer"), "initial.stackPointer", 0xFF), decimalFlag);
      }

      var externals = keys.TryGetValue("externals", out var externalsElement) ? List(externalsElement, "externals", (element, at) => {
        var routine = Properties(element, at, "name", "address", "reads", "writes", "effect");
        return new ExternalRoutine(Text(Required(routine, at, "name"), at + ".name"), (ushort)Address(Required(routine, at, "address"), at + ".address", 0xFFFF),
          Text(Required(routine, at, "reads"), at + ".reads"), Text(Required(routine, at, "writes"), at + ".writes"), Text(Required(routine, at, "effect"), at + ".effect"));
      }) : [];

      var free = keys.TryGetValue("freeZeroPage", out var freeElement) ? List(freeElement, "freeZeroPage", (element, at) => {
        var span = Properties(element, at, "start", "end");
        var start = Address(Required(span, at, "start"), at + ".start", 0xFF);
        var end = Address(Required(span, at, "end"), at + ".end", 0xFF);
        return end >= start ? new ZeroPageSpan((byte)start, (byte)end) : throw new ProfileProblem($"{at}: end {Hex(end)} lies before start {Hex(start)}");
      }) : [];

      var ports = keys.TryGetValue("ports", out var portsElement) ? List(portsElement, "ports", (element, at) => {
        var port = Properties(element, at, "name", "start", "end");
        var name = Text(Required(port, at, "name"), at + ".name");
        var start = Address(Required(port, at, "start"), at + ".start", 0xFFFF);
        var end = Address(Required(port, at, "end"), at + ".end", 0xFFFF);
        return end >= start ? new PortRange(name, (ushort)start, (ushort)end) : throw new ProfileProblem($"{at}: end {Hex(end)} lies before start {Hex(start)}");
      }) : [];
      if (ports.GroupBy(port => port.Name, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
        throw new ProfileProblem($"port range '{twice.Key}' is named twice");

      return new(id, cpu, load, entries, regions, initial, externals, free) { UnstatedExecutable = unstated.ToImmutable(), Ports = ports };
    }

    private static Dictionary<string, JsonElement> Properties(JsonElement element, string at, params string[] allowed) {
      if (element.ValueKind != JsonValueKind.Object)
        throw new ProfileProblem($"{at}: an object is required");

      var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
      foreach (var property in element.EnumerateObject()) {
        if (!allowed.Contains(property.Name, StringComparer.Ordinal))
          throw new ProfileProblem($"{Join(at, property.Name)}: unknown property");
        if (!result.TryAdd(property.Name, property.Value))
          throw new ProfileProblem($"{Join(at, property.Name)}: given twice");
      }
      return result;
    }

    private static string Join(string at, string name) => at.Length == 0 ? name : at + "." + name;

    private static JsonElement Required(Dictionary<string, JsonElement> keys, string at, string name)
      => keys.TryGetValue(name, out var element) ? element : throw new ProfileProblem($"{Join(at, name)} is required");

    private static string Text(JsonElement element, string at)
      => element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } text ? text : throw new ProfileProblem($"{at}: a non-empty string is required");

    private static ImmutableArray<T> List<T>(JsonElement element, string at, Func<JsonElement, string, T> item) {
      if (element.ValueKind != JsonValueKind.Array)
        throw new ProfileProblem($"{at}: a list is required");
      return [.. element.EnumerateArray().Select((child, index) => item(child, $"{at}[{index}]"))];
    }

    private static ulong Address(JsonElement element, string at, ulong maximum) {
      var value = Number(element, at);
      return value <= maximum ? value : throw new ProfileProblem($"{at}: {Hex(value)} exceeds {Hex(maximum)}");
    }

    /// <summary>A load address or an entry point: beyond the 16-bit address space it is <c>PLY3402</c>, not a malformed document.</summary>
    private static ushort Wide(JsonElement element, string at, string what) {
      var value = Number(element, at);
      return value <= 0xFFFF ? (ushort)value : throw new ProfileProblem($"{what} {Hex(value)} lies outside the 16-bit address space", true);
    }

    private static ulong Number(JsonElement element, string at)
      => element.ValueKind == JsonValueKind.String && TryParseAddress(element.GetString(), out var value)
        ? value
        : throw new ProfileProblem($"{at}: an address is required: a string of decimal digits, 0x and hex digits, or $ and hex digits");

    private static AddressKind Kind(JsonElement element, string at)
      => element.ValueKind == JsonValueKind.String && element.GetString() switch {
        "ram" => AddressKind.Ram,
        "rom" => AddressKind.Rom,
        "stack" => AddressKind.Stack,
        "mmio" => AddressKind.Mmio,
        "unmapped" => AddressKind.Unmapped,
        _ => (AddressKind?)null
      } is { } kind ? kind : throw new ProfileProblem($"{at}: one of ram, rom, stack, mmio, unmapped is required");

  }

}
