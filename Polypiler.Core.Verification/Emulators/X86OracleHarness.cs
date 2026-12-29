using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>The code the x86 oracle runs: assembly text or an image of bytes.</summary>
public abstract record X86Code;

/// <summary>
/// Assembly text in the LLVM assembler's Intel syntax, which the harness includes as it is: a snippet
/// runs inline and ends by falling through; a routine is entered at <paramref name="Symbol"/>.
/// </summary>
/// <param name="Path">The fixture's file, as provenance and diagnostics name it.</param>
/// <param name="Text">The text.</param>
/// <param name="Symbol">The label of the routine the shape <see cref="HarnessShape.Call"/> calls; <see langword="null"/> for a snippet.</param>
public sealed record X86AssemblySource(string Path, string Text, string? Symbol = null) : X86Code;

/// <summary>Machine code placed unmodified at <paramref name="LoadAddress"/> and entered at <paramref name="Entry"/>.</summary>
/// <param name="Bytes">The bytes.</param>
/// <param name="LoadAddress">The address of the first byte.</param>
/// <param name="Entry">The address execution starts at; inside the image.</param>
public sealed record X86Image(ReadOnlyMemory<byte> Bytes, ulong LoadAddress, ulong Entry) : X86Code;

/// <summary>What the x86 oracle is asked to run (#941).</summary>
/// <param name="FixtureId">The fixture's ID, as a diagnostic names it.</param>
/// <param name="Code">The code under test.</param>
/// <param name="Shape">How the code is entered.</param>
/// <param name="Vectors">The vectors and the projection; the expected parts are not read, except the scripted results of external calls.</param>
public sealed record X86OracleRequest(string FixtureId, X86Code Code, HarnessShape Shape, MachineVectorFile Vectors);

/// <summary>
/// Builds the harness program of each vector of an x86 fixture and reads its capture back as an
/// observable trace (#941). The program is assembled with <c>clang</c>, linked with <c>lld</c> into a
/// static ELF32 executable and run by <c>qemu-i386 -cpu max</c>, or directly on an x86 Linux host for
/// the native cross-check. Nothing here computes an expected value: every value of a trace is one the
/// program printed.
/// </summary>
public sealed class X86OracleHarness {

  /// <summary>The producer the traces name.</summary>
  public const string Producer = "qemu-user";

  /// <summary>The toolchain of <c>tooling/toolchains.lock</c> that runs the program.</summary>
  public const string Emulator = "qemu-i386";

  /// <summary>The executable the build writes.</summary>
  public const string Program = "harness.elf";

  private static readonly Regex _symbol = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

  // The sub-registers of the capture: name, root, shift, bits.
  private static readonly ImmutableDictionary<string, (string Root, int Shift, int Bits)> _views = Views();

  private static readonly ImmutableDictionary<int, string> _trapKinds = new Dictionary<int, string> {
    [4] = "undefined-instruction", [5] = "breakpoint", [8] = "divide-error", [11] = "access-fault"
  }.ToImmutableDictionary();

  private readonly RunLimits _limits;

  /// <summary>Creates a harness.</summary>
  /// <param name="limits">The limits of each build and run, or the repository defaults.</param>
  public X86OracleHarness(RunLimits? limits = null) => this._limits = limits ?? RunLimits.Default;

  /// <summary>Whether a register can be observed: a general register, its 16-bit half or one of its bytes.</summary>
  /// <param name="name">The register's name.</param>
  public static bool Observes(string name) => _views.ContainsKey(name);

  /// <summary>The trap kind a signal reports, or <see langword="null"/> for a signal the harness does not handle.</summary>
  /// <param name="signal">The signal number.</param>
  public static string? TrapKind(int signal) => _trapKinds.GetValueOrDefault(signal);

  /// <summary>Checks a request before any tool runs.</summary>
  /// <param name="request">The request.</param>
  /// <returns>The first problem, or <see langword="null"/> when the request can run.</returns>
  public static Diagnostic? Validate(X86OracleRequest request) {
    ArgumentNullException.ThrowIfNull(request);
    var file = request.Vectors;
    var fixture = request.FixtureId;
    if (file.Isa != "x86")
      return Failed(fixture, $"the x86 oracle runs machine profile 'x86', not '{file.Isa}'");
    if (Unobservable(file) is { } what)
      return Diagnostic.Create(X86OracleDiagnostics.Unobservable, null, fixture, what);
    if (file.Observe.Memory.Sum(span => (long)span.Length) > X86HarnessTemplate.ObservedLimit)
      return Failed(fixture, $"the observed ranges hold more than {X86HarnessTemplate.ObservedLimit} bytes");

    (ulong Start, ulong End)? image = null;
    switch (request.Code) {
      case X86Image code:
        var end = code.LoadAddress + (ulong)code.Bytes.Length;
        if (code.Bytes.IsEmpty || code.LoadAddress < X86HarnessTemplate.LowestAddress || end > X86HarnessTemplate.CodeAddress)
          return Failed(fixture, $"the image must hold at least one byte between {TraceEvent.Hex(X86HarnessTemplate.LowestAddress)} and {TraceEvent.Hex((ulong)X86HarnessTemplate.CodeAddress)}");
        if (code.Entry < code.LoadAddress || code.Entry >= end)
          return Failed(fixture, $"the entry {TraceEvent.Hex(code.Entry)} lies outside the image");
        image = (code.LoadAddress, end);
        break;
      case X86AssemblySource { Symbol: { } symbol } when !_symbol.IsMatch(symbol):
        return Failed(fixture, $"'{symbol}' is not a label the harness can call");
      case X86AssemblySource { Symbol: null } when request.Shape == HarnessShape.Call:
        return Failed(fixture, "the call shape needs the label of the routine");
    }

    foreach (var vector in file.Vectors)
      if (ValidateVector(request, vector, image) is { } problem)
        return problem;

    return null;
  }

  /// <summary>The plan that builds and runs the harness of one vector.</summary>
  /// <param name="request">The request, which <see cref="Validate"/> accepted.</param>
  /// <param name="vector">One of its vectors.</param>
  /// <param name="native">Whether the program runs directly on the host instead of in the emulator.</param>
  public RunPlan Build(X86OracleRequest request, MachineVector vector, bool native = false) {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(vector);
    var call = request.Shape == HarnessShape.Call ? X86CallContract.Parse(vector.Call!.Contract) : null;
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    string entry;
    ulong address;
    if (request.Code is X86Image image) {
      files[X86HarnessTemplate.CodeImage] = image.Bytes;
      entry = $".Lcode+{(image.Entry - image.LoadAddress).ToString(CultureInfo.InvariantCulture)}";
      address = image.LoadAddress;
    } else {
      var source = (X86AssemblySource)request.Code;
      files[X86HarnessTemplate.CodeSource] = Encoding.UTF8.GetBytes(source.Text);
      entry = call is null ? ".Lcode" : source.Symbol!;
      address = X86HarnessTemplate.CodeAddress;
    }

    var harness = X86HarnessTemplate.Source(vector, call, entry, request.Code is X86Image, request.Vectors.Observe.Memory, Stubs(vector));
    files[X86HarnessTemplate.HarnessSource] = Encoding.ASCII.GetBytes(harness);
    files[X86HarnessTemplate.LinkerScript] = Encoding.ASCII.GetBytes(X86HarnessTemplate.Script(address));
    return new(files,
      [new("clang", "--target=i386-unknown-linux-gnu", "-c", X86HarnessTemplate.HarnessSource, "-o", "harness.o"),
        new("lld", "-m", "elf_i386", "-static", "-nostdlib", "--build-id=none", "-T", X86HarnessTemplate.LinkerScript, "-o", Program, "harness.o")],
      native ? ProcessSpec.Built(Program) : new(Emulator, "-cpu", "max", Program), this._limits, TrustLevel.Untrusted);
  }

  /// <summary>Reads the capture of one vector's run.</summary>
  /// <param name="result">What the run produced.</param>
  /// <param name="request">The request.</param>
  /// <param name="vector">The vector that ran.</param>
  /// <param name="sink">Receives why there is no trace.</param>
  /// <returns>The trace, or <see langword="null"/> when the run produced none an oracle may use.</returns>
  public static ObservableTrace? Parse(RunResult result, X86OracleRequest request, MachineVector vector, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(result);
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(vector);
    ArgumentNullException.ThrowIfNull(sink);
    var fixture = request.FixtureId;
    if (result.Outcome != RunOutcome.Completed) {
      var causes = result.Diagnostics.Select(item => item.Cause is { Length: > 0 } cause ? $"{item.Code}: {item.Message}: {cause.Trim()}" : $"{item.Code}: {item.Message}");
      sink.Report(Failed(fixture, $"vector '{vector.Name}' ended with {result.Outcome}: {string.Join("; ", causes)}"));
      return null;
    }

    if (result.Isolation != IsolationLevel.Isolated) {
      sink.Report(Failed(fixture, $"vector '{vector.Name}' did not run in an isolated process"));
      return null;
    }

    string? kind = null;
    if (result.ExitCode != 0) {
      kind = result.ExitCode > 128 ? TrapKind(result.ExitCode - 128) : null;
      if (kind is null) {
        var pages = X86HarnessTemplate.Pages(vector.Initial.Memory.Select(block => (block.Address, (ulong)block.Bytes.Length))
          .Concat(request.Vectors.Observe.Memory.Select(span => (span.Address, (ulong)span.Length))));
        sink.Report(result.ExitCode == X86HarnessTemplate.MapFailed && pages.Count > 0
          ? Diagnostic.Create(X86OracleDiagnostics.Unplaceable, null, fixture, TraceEvent.Hex(pages[0].Start), TraceEvent.Hex(pages[^1].End - 1), $"vector '{vector.Name}': the emulator refused to map its pages")
          : Failed(fixture, $"vector '{vector.Name}' exited with {result.ExitCode}{(result.ExitCode == X86HarnessTemplate.LogFull ? $" after more than {X86HarnessTemplate.CallLimit} external calls" : "")}"));
        return null;
      }
    }

    var lines = Encoding.ASCII.GetString(result.Stdout.Span).Split('\n');
    var observe = request.Vectors.Observe;
    var expected = kind is null ? 2 + observe.Memory.Length : 1;
    if (lines.Length != expected + 1 || lines[^1].Length != 0) {
      sink.Report(Failed(fixture, $"vector '{vector.Name}' printed {lines.Length - 1} line(s) where the capture has {expected}"));
      return null;
    }

    var stubs = Stubs(vector);
    if (Field(lines[expected - 1], "ext") is not { } log || Calls(log, stubs) is not { } calls) {
      sink.Report(Failed(fixture, $"vector '{vector.Name}' printed a malformed external-call log"));
      return null;
    }

    var events = ImmutableArray.CreateBuilder<TraceEvent>();
    if (observe.EventKinds.Contains(TraceEvent.ExternalKind))
      events.AddRange(calls);

    if (kind is not null) {
      if (observe.EventKinds.Contains(TraceEvent.TrapKind))
        events.Add(new Trap(kind, null, null));
      return new(MachineSnapshot.Empty, events.ToImmutable(), TraceOutcome.Trapped);
    }

    if (Field(lines[0], "regs") is not { Length: X86HarnessTemplate.RegisterBytes } registers) {
      sink.Report(Failed(fixture, $"vector '{vector.Name}' printed a malformed register capture"));
      return null;
    }

    var memory = ImmutableArray.CreateBuilder<MemoryBytes>(observe.Memory.Length);
    for (var index = 0; index < observe.Memory.Length; ++index) {
      var span = observe.Memory[index];
      if (Field(lines[1 + index], "mem") is not { } bytes || bytes.Length != span.Length) {
        sink.Report(Failed(fixture, $"vector '{vector.Name}' printed a malformed capture of the range at {TraceEvent.Hex(span.Address)}"));
        return null;
      }

      memory.Add(new(span.Address, [.. bytes]));
    }

    var values = ImmutableDictionary.CreateBuilder<string, ulong>(StringComparer.Ordinal);
    foreach (var name in observe.Registers) {
      var (root, shift, bits) = _views[name];
      var word = BinaryPrimitives.ReadUInt32LittleEndian(registers.AsSpan(4 * X86HarnessTemplate.Registers.IndexOf(root)));
      values[name] = (word >> shift) & (uint)((1UL << bits) - 1);
    }

    var eflags = BinaryPrimitives.ReadUInt32LittleEndian(registers.AsSpan(32));
    var flags = ImmutableDictionary.CreateBuilder<string, bool?>(StringComparer.Ordinal);
    foreach (var flag in observe.Flags)
      flags[flag] = (eflags >> X86HarnessTemplate.FlagBits[flag] & 1) != 0;

    if (observe.EventKinds.Contains(TraceEvent.ReturnKind)) {
      var returns = vector.Call is { } call && X86CallContract.Parse(call.Contract)!.Returns;
      events.Add(new Return(returns ? BinaryPrimitives.ReadUInt32LittleEndian(registers) : null));
    }

    return new(new(values.ToImmutable(), flags.ToImmutable(), memory.ToImmutable()), events.ToImmutable(), TraceOutcome.Returned);
  }

  /// <summary>The external routines of a vector: one per symbol its expected trace calls, with the convention and the scripted result it names.</summary>
  /// <param name="vector">The vector.</param>
  public static IReadOnlyList<X86Stub> Stubs(MachineVector vector) {
    ArgumentNullException.ThrowIfNull(vector);
    var stubs = new List<X86Stub>();
    foreach (var call in vector.Expected.Events.OfType<ExternalCall>())
      if (stubs.All(stub => stub.Symbol != call.Symbol))
        stubs.Add(new(call.Symbol, new(call.Abi!, call.Arguments.Length, true), call.Result!.Value));
    return stubs;
  }

  private static Diagnostic? ValidateVector(X86OracleRequest request, MachineVector vector, (ulong Start, ulong End)? image) {
    var fixture = request.FixtureId;
    if (request.Shape == HarnessShape.Snippet && vector.Call is not null)
      return Failed(fixture, $"vector '{vector.Name}' names a call, which the snippet shape does not make");
    if (request.Shape == HarnessShape.Call) {
      if (vector.Call is null)
        return Failed(fixture, $"vector '{vector.Name}' names no call for the call shape");
      if (X86CallContract.Parse(vector.Call.Contract) is not { } contract)
        return Failed(fixture, $"vector '{vector.Name}': '{vector.Call.Contract}' is not a cdecl, stdcall or fastcall contract with integer types of at most 32 bits");
      if (contract.Arguments != vector.Call.Arguments.Length)
        return Failed(fixture, $"vector '{vector.Name}' passes {vector.Call.Arguments.Length} argument(s) to a contract of {contract.Arguments}");
      if (vector.Call.Arguments.Any(argument => argument > uint.MaxValue))
        return Failed(fixture, $"vector '{vector.Name}' passes an argument wider than 32 bits");
    }

    if (vector.Initial.Registers.Keys.FirstOrDefault(name => !X86HarnessTemplate.Settable.Contains(name)) is { } register)
      return Failed(fixture, $"vector '{vector.Name}' sets '{register}'; the harness sets only {string.Join(", ", X86HarnessTemplate.Settable)}");
    if (vector.Initial.Flags.FirstOrDefault(pair => !X86HarnessTemplate.FlagBits.ContainsKey(pair.Key) || pair.Value is null).Key is { } flag)
      return Failed(fixture, $"vector '{vector.Name}' leaves the initial flag '{flag}' undefined or names one the harness does not set");

    var blocks = vector.Initial.Memory.Select(block => (block.Address, Length: (ulong)block.Bytes.Length))
      .Concat(request.Vectors.Observe.Memory.Select(span => (span.Address, Length: (ulong)span.Length)));
    foreach (var (address, length) in blocks.Where(block => block.Length > 0)) {
      var end = address + length;
      var reason = address < X86HarnessTemplate.LowestAddress ? $"the lowest address the harness maps is {TraceEvent.Hex(X86HarnessTemplate.LowestAddress)}"
        : end > X86HarnessTemplate.CodeAddress ? $"the harness occupies {TraceEvent.Hex((ulong)X86HarnessTemplate.CodeAddress)}..{TraceEvent.Hex(X86HarnessTemplate.HarnessEnd - 1)}"
        : image is { } code && address < code.End && end > code.Start ? $"the code under test occupies {TraceEvent.Hex(code.Start)}..{TraceEvent.Hex(code.End - 1)}"
        : null;
      if (reason is not null)
        return Diagnostic.Create(X86OracleDiagnostics.Unplaceable, null, fixture, TraceEvent.Hex(address), TraceEvent.Hex(end - 1), reason);
    }

    var symbols = new Dictionary<string, (string? Abi, int Arguments)>(StringComparer.Ordinal);
    foreach (var call in vector.Expected.Events.OfType<ExternalCall>()) {
      if (!_symbol.IsMatch(call.Symbol) || !X86CallContract.IsConvention(call.Abi) || call.Result is null)
        return Failed(fixture, $"vector '{vector.Name}': the external call of '{call.Symbol}' needs a label, the convention cdecl, stdcall or fastcall and a scripted result");
      if (call.Arguments.Any(argument => argument > uint.MaxValue))
        return Failed(fixture, $"vector '{vector.Name}': the external call of '{call.Symbol}' passes an argument wider than 32 bits");
      if (symbols.TryGetValue(call.Symbol, out var seen) && seen != (call.Abi, call.Arguments.Length))
        return Failed(fixture, $"vector '{vector.Name}' calls '{call.Symbol}' under two contracts");
      symbols[call.Symbol] = (call.Abi, call.Arguments.Length);
    }

    return null;
  }

  private static string? Unobservable(MachineVectorFile file) {
    var observe = file.Observe;
    if (observe.Cycles || file.Limits?.MaxCycles is not null)
      return "cycles";
    if (file.Limits?.MaxSteps is not null)
      return "instruction counts";
    if (observe.EventKinds.FirstOrDefault(kind => kind is TraceEvent.DeviceKind or TraceEvent.MemoryWriteKind) is { } kind)
      return $"the event kind '{kind}'";
    if (observe.Registers.FirstOrDefault(name => !Observes(name)) is { } register)
      return $"the register '{register}'";
    if (observe.Flags.FirstOrDefault(name => !X86HarnessTemplate.FlagBits.ContainsKey(name)) is { } flag)
      return $"the flag '{flag}'";
    return null;
  }

  private static byte[]? Field(string line, string name)
    => line.StartsWith(name + "=", StringComparison.Ordinal) ? Hex.TryParse(line[(name.Length + 1)..]) : null;

  private static ImmutableArray<TraceEvent>? Calls(byte[] log, IReadOnlyList<X86Stub> stubs) {
    var calls = ImmutableArray.CreateBuilder<TraceEvent>();
    var at = 0;
    while (at < log.Length) {
      if (log.Length - at < 4)
        return null;
      var index = BinaryPrimitives.ReadInt32LittleEndian(log.AsSpan(at));
      if (index < 0 || index >= stubs.Count || log.Length - at < 4 + 4 * stubs[index].Contract.Arguments)
        return null;

      var stub = stubs[index];
      var arguments = Enumerable.Range(0, stub.Contract.Arguments).Select(argument => (ulong)BinaryPrimitives.ReadUInt32LittleEndian(log.AsSpan(at + 4 + 4 * argument))).ToImmutableArray();
      calls.Add(new ExternalCall(stub.Symbol, stub.Contract.Convention, arguments, stub.Result));
      at += 4 + 4 * stub.Contract.Arguments;
    }

    return calls.ToImmutable();
  }

  private static Diagnostic Failed(string fixture, string cause) => Diagnostic.Create(OracleDiagnostics.OracleFailed, null, Producer, fixture, cause);

  private static ImmutableDictionary<string, (string Root, int Shift, int Bits)> Views() {
    var views = ImmutableDictionary.CreateBuilder<string, (string, int, int)>(StringComparer.Ordinal);
    foreach (var root in X86HarnessTemplate.Registers) {
      views[root] = (root, 0, 32);
      views[root[1..]] = (root, 0, 16);
    }

    foreach (var (letter, root) in new[] { ('a', "eax"), ('c', "ecx"), ('d', "edx"), ('b', "ebx") }) {
      views[$"{letter}l"] = (root, 0, 8);
      views[$"{letter}h"] = (root, 8, 8);
    }

    return views.ToImmutable();
  }

}
