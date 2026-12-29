using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Emulators;
using Polypiler.Core.Verification.Running;
using Polypiler.Tooling.Bench;
using Polypiler.Tooling.Commands;

namespace Polypiler.Tooling.Machine;

/// <summary>
/// <c>polypiler-tooling machine vectors --isa x86 --fixture &lt;dir&gt; [--write]</c> (#941): runs every
/// <c>*.mvec.json</c> below the folder, each with the assembly file of the same name beside it, through
/// the x86 emulator oracle. Without <c>--write</c> it checks that each vector's expected trace is what
/// the emulator produces; with it, it writes the produced traces as the expected parts, with the
/// provenance <c>reference-run</c> by <c>qemu-user</c> from the assembly file and its SHA-256. A vector
/// file with calls is the call shape, and its routine is the label named like the file with
/// <c>-</c> as <c>_</c>; any other is the snippet shape.
/// </summary>
public sealed class VectorsCommand {

  /// <summary>The verb the command is invoked by.</summary>
  public const string Verb = "machine";

  /// <summary>The sub-command.</summary>
  public const string Vectors = "vectors";

  private readonly string _currentDirectory;
  private readonly Func<string, ICrossLanguageRunner> _runners;

  /// <summary>Creates the command for the current directory with the toolchains of its lock and the host's sandbox.</summary>
  public VectorsCommand() : this(Environment.CurrentDirectory, HostRunner) { }

  /// <summary>The runner of a repository root: the host's sandbox over the toolchains of its lock.</summary>
  /// <param name="root">The repository root.</param>
  public static ICrossLanguageRunner HostRunner(string root) {
    var resolver = BenchCommand.LockToolchains(root).Resolver;
    return new CrossLanguageRunner(SandboxFactory.ForHost(resolver), resolver);
  }

  /// <summary>Creates the command with what it reads from the machine given.</summary>
  /// <param name="currentDirectory">The repository root: where <c>spec/machine</c> and the lock are read and relative paths start.</param>
  /// <param name="runners">The runner of a repository root.</param>
  public VectorsCommand(string currentDirectory, Func<string, ICrossLanguageRunner> runners) {
    this._currentDirectory = currentDirectory ?? throw new ArgumentNullException(nameof(currentDirectory));
    this._runners = runners ?? throw new ArgumentNullException(nameof(runners));
  }

  /// <summary>Runs the arguments that follow the verb.</summary>
  /// <param name="args">The arguments after <see cref="Verb"/>.</param>
  /// <param name="output">Receives one line per file and the summary.</param>
  /// <param name="error">Receives the differences, the oracle's diagnostics and the refusal of a command line.</param>
  /// <returns>0 when every file agrees or was written, 1 when one differs or failed, 2 for a command line that cannot be understood.</returns>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    if (args.Count == 0 || args[0] != Vectors)
      return Usage(error, args.Count == 0 ? $"{Verb} needs '{Vectors}'" : $"unknown {Verb} command '{args[0]}'");

    string? isa = null, folder = null;
    var write = false;
    for (var index = 1; index < args.Count; ++index) {
      switch (args[index]) {
        case "--write":
          write = true;
          continue;
        case "--isa" or "--fixture" when index + 1 == args.Count:
          return Usage(error, $"option '{args[index]}' requires a value");
        case "--isa":
          isa = args[++index];
          continue;
        case "--fixture":
          folder = args[++index];
          continue;
        default:
          return Usage(error, $"unknown option '{args[index]}'");
      }
    }

    if (isa is null || folder is null)
      return Usage(error, "machine vectors needs --isa and --fixture");
    if (isa != "x86")
      return Usage(error, $"machine vectors has no emulator oracle for isa '{isa}'; it runs x86");

    var root = Path.GetFullPath(folder, this._currentDirectory);
    if (!Directory.Exists(root)) {
      error.WriteLine($"{Program.Name}: fixture folder '{folder}' does not exist");
      return Program.Failure;
    }

    var profile = IsaProfile.Load(Path.Combine(this._currentDirectory, "spec", "machine", "x86.yaml"));
    var oracle = new X86EmulatorOracle(this._runners(this._currentDirectory));
    var files = Directory.GetFiles(root, "*.mvec.json", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal).ToArray();
    var failed = 0;
    foreach (var file in files)
      if (!this.Check(file, profile, oracle, write, output, error))
        ++failed;

    output.WriteLine($"{files.Length} file(s), {failed} differing or failed");
    return failed == 0 ? Program.Success : Program.Failure;
  }

  private bool Check(string file, IsaProfile profile, X86EmulatorOracle oracle, bool write, TextWriter output, TextWriter error) {
    var name = Path.GetRelativePath(this._currentDirectory, file).Replace('\\', '/');
    var source = file[..^".mvec.json".Length] + ".s";
    if (!File.Exists(source)) {
      error.WriteLine($"{name}: no assembly file '{Path.GetFileName(source)}' beside it");
      return false;
    }

    MachineVectorFile vectors;
    try {
      vectors = MachineVectorFile.Load(file, profile);
    } catch (MachineException exception) {
      error.WriteLine(exception.Message);
      return false;
    }

    var call = vectors.Vectors.Any(vector => vector.Call is not null);
    var symbol = call ? Path.GetFileName(source)[..^2].Replace('-', '_') : null;
    var text = File.ReadAllText(source);
    var request = new X86OracleRequest(vectors.Fixture, new X86AssemblySource(source, text, symbol), call ? HarnessShape.Call : HarnessShape.Snippet, vectors);
    var sink = new DiagnosticBag();
    var traces = oracle.Run(request, sink);
    if (sink.Items.Count > 0) {
      foreach (var diagnostic in sink.Items)
        error.WriteLine($"{name}: {diagnostic}");
      return false;
    }

    if (write) {
      var sourceName = Path.GetRelativePath(Path.GetDirectoryName(file)!, source).Replace('\\', '/');
      var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(source)));
      var produced = vectors.Vectors.Select((vector, index) => vector with { Expected = Kept(vector, traces[index], vectors.Observe) }).ToImmutableArray();
      new MachineVectorFile(vectors.Fixture, vectors.Isa, new("reference-run", X86OracleHarness.Producer, $"{sourceName} sha256:{hash}"), vectors.Observe, vectors.Limits, produced).Save(file);
      output.WriteLine($"{name}: written, {produced.Length} vector(s)");
      return true;
    }

    var differing = 0;
    for (var index = 0; index < vectors.Vectors.Length; ++index) {
      var difference = TraceComparer.Compare(vectors.Vectors[index].Expected, traces[index], vectors.Observe);
      if (difference.Equal)
        continue;
      error.WriteLine($"{name}: vector '{vectors.Vectors[index].Name}' differs: {difference.What} is {difference.Expected} in the file, {difference.Actual} in the emulator");
      ++differing;
    }

    output.WriteLine(differing == 0 ? $"{name}: {vectors.Vectors.Length} vector(s) agree" : $"{name}: {differing} of {vectors.Vectors.Length} vector(s) differ");
    return differing == 0;
  }

  // The scripted results of the external calls are inputs: a projection that does not compare external
  // calls still keeps them, so that the next run has its stubs.
  private static ObservableTrace Kept(MachineVector vector, ObservableTrace produced, TraceProjection observe)
    => observe.EventKinds.Contains(TraceEvent.ExternalKind)
      ? produced
      : produced with { Events = [.. vector.Expected.Events.OfType<ExternalCall>(), .. produced.Events] };

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
