using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Regions;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>
/// The emulator oracle of the NMOS 6502 (#1023, PRD §18.4, §23.1): py65's <c>MPU</c>, an emulator that
/// shares no code with Polypiler, runs a routine once per vector of a machine vector file and reports
/// what each run showed as an <see cref="ObservableTrace"/>. The driver <c>drive.py</c> runs under the
/// <c>py65</c> toolchain - a Python with the py65 package - through the cross-language runner; it holds
/// no CPU semantics of its own. A routine returns when it reaches the stop address, whose predecessor
/// the driver pushes as the return address.
/// </summary>
/// <param name="runner">The cross-language runner.</param>
/// <param name="platform">The platform profile: its external routines are recorded as calls and returned from, its <c>mmio</c> ranges are devices. Without one nothing is external and nothing is a device.</param>
public sealed class Py65Oracle(ICrossLanguageRunner runner, MachineProfile? platform = null) : IEmulatorOracle {

  /// <summary>The ISA the oracle runs.</summary>
  public const string IsaName = "mos6502";

  /// <summary>The key of the toolchain in <c>tooling/toolchains.lock</c>: a Python with the py65 package.</summary>
  public const string Toolchain = "py65";

  /// <summary>The producer of the traces, in a vector file's provenance.</summary>
  public const string ProducerName = "py65";

  /// <summary>The only processor mode py65's <c>mpu6502.MPU</c> runs.</summary>
  public const string Mode = "nmos";

  /// <summary>The address a routine returns to unless the image covers it.</summary>
  public const ushort DefaultStop = 0xFFF8;

  /// <summary>The driver, embedded.</summary>
  public const string DriverFile = "drive.py";

  private const string RequestFile = "request.json";

  private const string ImageFile = "image.bin";

  private const string SampleFile = "sample.json";

  /// <summary>The bits of the status register P by flag name, as <c>spec/machine/mos6502.yaml</c> places them; bit 5 is always set.</summary>
  private static readonly ImmutableArray<(string Flag, int Bit)> _flags = [("C", 0), ("Z", 1), ("I", 2), ("D", 3), ("B", 4), ("V", 6), ("N", 7)];

  private readonly ICrossLanguageRunner _runner = runner ?? throw new ArgumentNullException(nameof(runner));

  private bool _checked;

  /// <inheritdoc />
  public string Isa => IsaName;

  /// <summary>The platform profile, if any.</summary>
  public MachineProfile? Platform { get; } = platform;

  /// <summary>
  /// A single-step sample in the format of SingleStepTests/65x02 that py65 is checked against before
  /// its first run; any disagreement fails every run of this oracle (<c>PLY0050</c>). <see langword="null"/>: no check.
  /// </summary>
  public string? SelfCheckSample { get; init; }

  /// <inheritdoc />
  public ImmutableArray<ObservableTrace> Run(MachineVectorFile vectors, EmulatorProgram program, IDiagnosticSink sink)
    => this.RunAsync(vectors, program, sink).GetAwaiter().GetResult();

  /// <summary>Runs the program once per vector.</summary>
  /// <param name="vectors">The vectors and what the fixture observes.</param>
  /// <param name="program">The program; its mode must be <see cref="Mode"/>.</param>
  /// <param name="sink">Receives what went wrong: <c>PLY3450</c> for a fixture this oracle cannot run, <c>PLY0050</c> for a failed emulator, the runner's diagnostics.</param>
  /// <param name="cancellationToken">Cancels the run.</param>
  /// <returns>One trace per vector, in vector order; empty when anything went wrong.</returns>
  public async Task<ImmutableArray<ObservableTrace>> RunAsync(MachineVectorFile vectors, EmulatorProgram program, IDiagnosticSink sink, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(vectors);
    ArgumentNullException.ThrowIfNull(program);
    ArgumentNullException.ThrowIfNull(sink);
    if (Refusal(vectors, program) is { } refusal) {
      sink.Report(Diagnostic.Create(EmulatorDiagnostics.Py65Refused, null, vectors.Fixture, ProducerName, refusal));
      return [];
    }

    if (vectors.Vectors.IsEmpty)
      return [];

    if (!this._checked && this.SelfCheckSample is { } sample) {
      var problems = await this.SelfCheckAsync(sample, cancellationToken).ConfigureAwait(false);
      if (problems.Count > 0) {
        foreach (var item in problems)
          sink.Report(item);

        return [];
      }

      this._checked = true;
    }

    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) {
      [DriverFile] = Driver(),
      [RequestFile] = Encoding.UTF8.GetBytes(Request(vectors, program, this.Platform)),
      [ImageFile] = program.Image
    };
    var run = await this._runner.RunAsync(new RunPlan(files, [], new ProcessSpec(Toolchain, DriverFile, RequestFile, ImageFile), RunLimits.Default, TrustLevel.Untrusted), cancellationToken).ConfigureAwait(false);
    if (Failure(run) is { } failure) {
      foreach (var diagnostic in run.Diagnostics)
        sink.Report(diagnostic);

      sink.Report(Failed(vectors.Fixture, failure));
      return [];
    }

    var (traces, problem) = Parse(Encoding.UTF8.GetString(run.Stdout.Span), vectors);
    if (problem is not null) {
      sink.Report(Failed(vectors.Fixture, problem));
      return [];
    }

    return traces;
  }

  /// <summary>
  /// Replays a single-step sample through py65: one instruction per case from its initial state, the
  /// registers, the memory and the cycle count compared with the published final state.
  /// </summary>
  /// <param name="sample">The sample file.</param>
  /// <param name="cancellationToken">Cancels the run.</param>
  /// <returns>Empty when py65 agrees with every case; otherwise <c>PLY0050</c> naming the cases, or why the check could not run.</returns>
  public async Task<IReadOnlyList<Diagnostic>> SelfCheckAsync(string sample, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(sample);
    byte[] bytes;
    try {
      bytes = await File.ReadAllBytesAsync(sample, cancellationToken).ConfigureAwait(false);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return [Failed(sample, $"the single-step sample cannot be read: {exception.Message}")];
    }

    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [DriverFile] = Driver(), [SampleFile] = bytes };
    var run = await this._runner.RunAsync(new RunPlan(files, [], new ProcessSpec(Toolchain, DriverFile, "--self-check", SampleFile), RunLimits.Default, TrustLevel.Trusted), cancellationToken).ConfigureAwait(false);
    if (Failure(run) is { } failure)
      return [.. run.Diagnostics, Failed(sample, failure)];

    return SelfCheckResult(Encoding.UTF8.GetString(run.Stdout.Span), sample);
  }

  /// <summary>Reads the driver's answer to a self-check.</summary>
  /// <param name="output">What the driver printed.</param>
  /// <param name="sample">The sample, for the diagnostics.</param>
  /// <returns>Empty when py65 agrees with every case; otherwise one <c>PLY0050</c>.</returns>
  public static IReadOnlyList<Diagnostic> SelfCheckResult(string output, string sample) {
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(sample);
    try {
      using var document = JsonDocument.Parse(output);
      var root = document.RootElement;
      var cases = root.GetProperty("cases").GetInt32();
      var disagreements = root.GetProperty("disagreements").EnumerateArray()
        .Select(item => $"{item.GetProperty("name").GetString()} ({string.Join(", ", item.GetProperty("differs").EnumerateArray().Select(part => part.GetString()))})")
        .ToList();
      if (cases == 0)
        return [Failed(sample, "the single-step sample holds no case")];

      return disagreements.Count == 0 ? [] : [Failed(sample, $"py65 disagrees with {disagreements.Count} of {cases} single-step cases: {string.Join("; ", disagreements.Take(5))}")];
    } catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException) {
      return [Failed(sample, $"the self-check printed no result: {Excerpt(output)}")];
    }
  }

  /// <summary>Why a fixture cannot be run: another ISA, another mode, or a stack pointer without room for the return address.</summary>
  /// <param name="vectors">The vectors.</param>
  /// <param name="program">The program.</param>
  /// <returns>The reason, or <see langword="null"/> when the oracle can run it.</returns>
  public static string? Refusal(MachineVectorFile vectors, EmulatorProgram program) {
    ArgumentNullException.ThrowIfNull(vectors);
    ArgumentNullException.ThrowIfNull(program);
    if (vectors.Isa != IsaName)
      return $"its isa is '{vectors.Isa}', not '{IsaName}'";
    if (program.Mode != Mode)
      return $"its mode is '{program.Mode}', not '{Mode}'";

    foreach (var vector in vectors.Vectors)
      if (Register(vector.Initial, "SP", 0xFF) < 1)
        return $"vector '{vector.Name}': the stack pointer leaves no room for the return address";

    return null;
  }

  /// <summary>
  /// The address a routine returns to: <see cref="DefaultStop"/>, or, when the image covers it, the first
  /// address after the image, or - for an image that reaches the end of memory - the address before it.
  /// </summary>
  /// <param name="program">The program.</param>
  /// <returns>The stop address.</returns>
  public static ushort StopAddress(EmulatorProgram program) {
    ArgumentNullException.ThrowIfNull(program);
    var end = program.LoadAddress + (ulong)program.Image.Length;
    if (program.LoadAddress > DefaultStop || end <= DefaultStop)
      return DefaultStop;

    return end <= 0xFFFF ? (ushort)end : (ushort)(program.LoadAddress - 1);
  }

  /// <summary>The request the driver reads: the image's place, the stop address, the platform's externals and devices, the limit and every vector's initial state.</summary>
  /// <param name="vectors">The vectors.</param>
  /// <param name="program">The program.</param>
  /// <param name="platform">The platform profile, if any.</param>
  /// <returns>The JSON text.</returns>
  public static string Request(MachineVectorFile vectors, EmulatorProgram program, MachineProfile? platform) {
    ArgumentNullException.ThrowIfNull(vectors);
    ArgumentNullException.ThrowIfNull(program);
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream)) {
      writer.WriteStartObject();
      writer.WriteNumber("load", program.LoadAddress);
      writer.WriteNumber("entry", program.Entry);
      writer.WriteNumber("stop", StopAddress(program));
      if (vectors.Limits?.MaxCycles is { } limit)
        writer.WriteNumber("maxCycles", limit);
      else
        writer.WriteNull("maxCycles");

      writer.WriteStartArray("externals");
      foreach (var routine in platform?.Externals ?? [])
        Object(writer, () => {
          writer.WriteString("name", routine.Name);
          writer.WriteNumber("address", routine.Address);
          writer.WriteStartArray("reads");
          foreach (var register in Reads(routine.Reads))
            writer.WriteStringValue(register);
          writer.WriteEndArray();
        });
      writer.WriteEndArray();
      writer.WriteStartArray("mmio");
      foreach (var range in platform?.Regions.Where(range => range.Kind == AddressKind.Mmio) ?? [])
        Object(writer, () => {
          writer.WriteNumber("start", range.Start);
          writer.WriteNumber("end", range.End);
        });
      writer.WriteEndArray();
      writer.WriteStartArray("observe");
      foreach (var span in vectors.Observe.Memory)
        Object(writer, () => {
          writer.WriteNumber("address", span.Address);
          writer.WriteNumber("length", span.Length);
        });
      writer.WriteEndArray();
      writer.WriteStartArray("vectors");
      foreach (var vector in vectors.Vectors)
        Object(writer, () => Vector(writer, vector));
      writer.WriteEndArray();
      writer.WriteEndObject();
    }

    return Encoding.UTF8.GetString(stream.ToArray());
  }

  private static void Vector(Utf8JsonWriter writer, MachineVector vector) {
    writer.WriteString("name", vector.Name);
    writer.WriteStartObject("registers");
    writer.WriteNumber("a", Register(vector.Initial, "A", 0));
    writer.WriteNumber("x", Register(vector.Initial, "X", 0));
    writer.WriteNumber("y", Register(vector.Initial, "Y", 0));
    writer.WriteNumber("sp", Register(vector.Initial, "SP", 0xFF));
    writer.WriteNumber("p", Status(vector.Initial));
    writer.WriteEndObject();
    writer.WriteStartArray("memory");
    foreach (var block in vector.Initial.Memory)
      Object(writer, () => {
        writer.WriteNumber("address", block.Address);
        writer.WriteString("hex", Convert.ToHexString(block.Bytes.AsSpan()));
      });
    writer.WriteEndArray();
  }

  /// <summary>The status register of an initial state: its <c>P</c> if given, else the flags it sets, bit 5 always on.</summary>
  /// <param name="state">The initial state.</param>
  /// <returns>The value of P.</returns>
  public static ulong Status(MachineSnapshot state) {
    ArgumentNullException.ThrowIfNull(state);
    if (state.Registers.TryGetValue("P", out var status))
      return status | 0x20;

    var value = 0x20UL;
    foreach (var (flag, bit) in _flags)
      if (state.Flags.TryGetValue(flag, out var set) && set == true)
        value |= 1UL << bit;

    return value;
  }

  private static ulong Register(MachineSnapshot state, string name, ulong fallback) => state.Registers.TryGetValue(name, out var value) ? value : fallback;

  /// <summary>The registers an external routine reads, as the driver names them: <c>A</c>, <c>X</c>, <c>Y</c> of the profile's list; <c>none</c> reads nothing.</summary>
  /// <param name="reads">The profile's list, such as <c>A</c> or <c>A,X</c>.</param>
  /// <returns>The driver's names, such as <c>a</c>.</returns>
  public static IEnumerable<string> Reads(string reads)
    => (reads ?? throw new ArgumentNullException(nameof(reads))).Split([',', ' ', '+', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(register => register.ToLowerInvariant())
      .Where(register => register is "a" or "x" or "y");

  private static void Object(Utf8JsonWriter writer, Action body) {
    writer.WriteStartObject();
    body();
    writer.WriteEndObject();
  }

  /// <summary>The traces of the driver's output, one JSON object per line and vector, in vector order.</summary>
  /// <param name="output">What the driver printed.</param>
  /// <param name="vectors">The vectors it ran.</param>
  /// <returns>The traces, or why the output is none.</returns>
  public static (ImmutableArray<ObservableTrace> Traces, string? Problem) Parse(string output, MachineVectorFile vectors) {
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(vectors);
    var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (lines.Length != vectors.Vectors.Length)
      return ([], $"the driver printed {lines.Length} result(s) for {vectors.Vectors.Length} vector(s): {Excerpt(output)}");

    var traces = ImmutableArray.CreateBuilder<ObservableTrace>(lines.Length);
    for (var index = 0; index < lines.Length; ++index) {
      try {
        using var document = JsonDocument.Parse(lines[index]);
        var root = document.RootElement;
        var name = root.GetProperty("name").GetString();
        if (name != vectors.Vectors[index].Name)
          return ([], $"result {index} is for vector '{name}', expected '{vectors.Vectors[index].Name}'");

        traces.Add(Trace(root));
      } catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) {
        return ([], $"result {index} is not a trace: {Excerpt(lines[index])}");
      }
    }

    return (traces.MoveToImmutable(), null);
  }

  private static ObservableTrace Trace(JsonElement root) {
    var registers = root.GetProperty("registers");
    var status = registers.GetProperty("p").GetUInt64();
    var snapshot = new MachineSnapshot(
      ImmutableDictionary.CreateRange(StringComparer.Ordinal, new[] { ("A", "a"), ("X", "x"), ("Y", "y"), ("SP", "sp"), ("P", "p"), ("PC", "pc") }
        .Select(pair => KeyValuePair.Create(pair.Item1, registers.GetProperty(pair.Item2).GetUInt64()))),
      ImmutableDictionary.CreateRange(StringComparer.Ordinal, _flags.Select(flag => KeyValuePair.Create(flag.Flag, (bool?)((status >> flag.Bit & 1) == 1)))),
      [.. root.GetProperty("memory").EnumerateArray().Select(block => new MemoryBytes(block.GetProperty("address").GetUInt64(), [.. Convert.FromHexString(block.GetProperty("hex").GetString()!)]))]);
    var events = root.GetProperty("events").EnumerateArray().Select(Event).ToImmutableArray();
    var outcome = root.GetProperty("outcome").GetString() switch {
      "returned" => TraceOutcome.Returned,
      "trapped" => TraceOutcome.Trapped,
      "budget-exceeded" => TraceOutcome.BudgetExceeded,
      var other => throw new FormatException($"unknown outcome '{other}'")
    };
    return new(snapshot, events, outcome, root.GetProperty("cycles").GetInt64());
  }

  private static TraceEvent Event(JsonElement item) => item.GetProperty("kind").GetString() switch {
    TraceEvent.MemoryWriteKind => new MemoryWrite(item.GetProperty("address").GetUInt64(), [item.GetProperty("value").GetByte()]),
    TraceEvent.DeviceKind => new DeviceAccess("mmio", item.GetProperty("address").GetUInt64(), 8, item.GetProperty("write").GetBoolean(), item.GetProperty("value").GetUInt64()),
    TraceEvent.ExternalKind => new ExternalCall(item.GetProperty("symbol").GetString()!, null, [.. item.GetProperty("arguments").EnumerateArray().Select(argument => argument.GetUInt64())], null),
    TraceEvent.TrapKind => new Trap(item.GetProperty("trap").GetString()!, null, item.GetProperty("at").GetUInt64()),
    TraceEvent.ReturnKind => new Return(null),
    var other => throw new FormatException($"unknown event kind '{other}'")
  };

  /// <summary>Why a run of the driver failed, or <see langword="null"/> when it completed with exit code 0.</summary>
  private static string? Failure(RunResult run) {
    if (run.Outcome != RunOutcome.Completed)
      return $"the driver did not complete ({run.Outcome})";

    return run.ExitCode == 0 ? null : $"the driver exited with {run.ExitCode.ToString(CultureInfo.InvariantCulture)}: {Excerpt(Encoding.UTF8.GetString(run.Stderr.Span))}";
  }

  private static Diagnostic Failed(string fixture, string problem) => Diagnostic.Create(OracleDiagnostics.OracleFailed, null, ProducerName, fixture, problem);

  private static string Excerpt(string text) {
    var trimmed = text.Trim();
    return trimmed.Length == 0 ? "nothing" : trimmed.Length <= 200 ? trimmed : trimmed[..200] + "…";
  }

  private static byte[] Driver() {
    using var stream = typeof(Py65Oracle).Assembly.GetManifestResourceStream("Polypiler.Core.Verification.Emulators.drive.py")!;
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    return copy.ToArray();
  }

}
