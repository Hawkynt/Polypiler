using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Polypiler.Cli.Verify;
using Polypiler.Core;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.BinaryFormats.Elf;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Cli;

internal static class LinkedElf {

  internal const string DefaultProfile = "linux-x86_64";
  internal static readonly IReadOnlyList<string> Profiles = ["linux-i386", DefaultProfile];
  private const string _output = "kernel.elf";
  private const string _kernelNamespace = "ply_kernel";
  private static readonly AsyncLocal<IToolchainResolver?> _resolverOverride = new();

  internal static IDisposable UseResolver(IToolchainResolver resolver) {
    var previous = _resolverOverride.Value;
    _resolverOverride.Value = resolver;
    return new ResolverScope(previous);
  }

  /// <summary>Reports an IR construct or entry signature outside the linked ELF target.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY4080", DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct, "'{0}' cannot be emitted as a linked Linux ELF kernel", "elf.backend.scalar");

  private static IrFunction? Entry(IrModule module)
    => module.Functions.FirstOrDefault(function => function.Name == "Run" && function.IsPublic
      && function.Parameters.Count == 0 && function.ReturnType == IrType.I32);

  internal static IReadOnlyList<Diagnostic> Check(IrModule module) {
    var diagnostics = IrVerifier.Verify(module);
    if (diagnostics.Count > 0)
      return diagnostics;

    if (Entry(module) is null)
      return Refuse("a module without a public parameterless Int32 Run");
    if (module.Constants.Count > 0 || module.Globals.Count > 0 || module.Types.Count > 0 || module.Initializer is not null
        || module.ForeignFunctions.Count > 0)
      return Refuse("module data, types or foreign functions");

    foreach (var function in module.Functions) {
      if (function.ReturnType != IrType.I32 || function.Parameters.Concat(function.Locals).Any(local => local.Type != IrType.I32))
        return Refuse($"function '{function.Name}' with values other than Int32");

      foreach (var statement in IrSequences.Statements(function.Body))
        if (statement is not (IrBlock or IrReturn or IrDeclare or IrAssign))
          return Refuse(statement.GetType().Name);

      foreach (var node in IrTree.Nodes(function.Body))
        if (node is not (IrLocalRef or IrConst or IrCall or IrBinary { Op: IrBinaryOp.Add }))
          return Refuse(node is IrBinary binary ? binary.Op.ToString() : node.GetType().Name);
    }

    return [];

    static IReadOnlyList<Diagnostic> Refuse(string reason) => [Diagnostic.Create(Unsupported, null, reason)];
  }

  internal static TargetEmission Emit(IrModule module, string profile) {
    if (!OperatingSystem.IsLinux())
      throw new LinkedElfFailure(Diagnostic.Create(VerifyDiagnostics.ToolchainMissing, null, "the linked ELF backend requires a Linux build host"));

    var resolver = _resolverOverride.Value ?? PathToolchainResolver.FromEnvironment();
    var compiler = Resolve(resolver, "clang");
    var linker = Resolve(resolver, "ld.lld");
    var sandbox = SandboxFactory.ForHost(resolver);
    var wide = profile == DefaultProfile;
    var triple = wide ? "x86_64-unknown-linux-gnu" : "i386-unknown-linux-gnu";
    var machine = wide ? "elf_x86_64" : "elf_i386";
    var arch = wide ? "-march=x86-64" : "-march=i386";
    var directory = Directory.CreateTempSubdirectory("polypiler-elf-");
    try {
      var entry = Entry(module)!;
      // Give the entry its C++ spelling before another function of similar spelling is named.
      var ordered = module with { Functions = [entry, .. module.Functions.Where(function => function != entry)] };
      var files = CppEmitter.Emit(ordered, options: new() { Namespace = _kernelNamespace });
      foreach (var file in files)
        File.WriteAllBytes(Path.Combine(directory.FullName, file.Path), file.GetBytes());

      var implementation = files.Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Path;
      File.AppendAllText(Path.Combine(directory.FullName, implementation),
        $"\nextern \"C\" std::int32_t polypiler_run() {{ return {_kernelNamespace}::run(); }}\n");
      File.WriteAllText(Path.Combine(directory.FullName, "cstdint"), """
        #pragma once
        namespace std {
        using int32_t = __INT32_TYPE__;
        using uint32_t = __UINT32_TYPE__;
        }
        """);
      File.WriteAllText(Path.Combine(directory.FullName, "start.s"), Start(wide));

      Run(sandbox, compiler, "compile ELF kernel", directory.FullName,
        ["--driver-mode=g++", "--target=" + triple, arch, "-std=c++17", "-O0", "-ffreestanding", "-fno-stack-protector",
          "-fno-exceptions", "-fno-rtti", "-fno-pic", "-fno-pie", "-fno-omit-frame-pointer", "-fno-unwind-tables",
          "-fno-asynchronous-unwind-tables", "-nostdinc++", "-isystem", ".", "-c", implementation, "-o", "kernel.o"]);
      Run(sandbox, compiler, "assemble ELF entry", directory.FullName, ["--target=" + triple, arch, "-c", "start.s", "-o", "start.o"]);
      Run(sandbox, linker, "link ELF executable", directory.FullName,
        ["-m", machine, "-static", "-nostdlib", "-z", "noexecstack", "-e", "_start", "-o", _output, "start.o", "kernel.o"]);
      var executable = Path.Combine(directory.FullName, _output);
      if (!File.Exists(executable))
        throw Failure("validate ELF executable", -1, "the linker did not produce kernel.elf");

      var bytes = File.ReadAllBytes(executable);
      var result = new ElfCodec().Read(bytes, null, _output);
      if (!result.Succeeded)
        throw Failure("validate ELF executable", -1, string.Join(Environment.NewLine, result.Problems));
      var image = result.Value!;
      if (image.Isa != (wide ? "x64" : "x86") || image.ByteOrder != ByteOrder.Little || image.ObjectType != "ET_EXEC" || image.Entries is not [var address]
          || image.SectionAt(address) is not { Executable: true } section || address - section.Address >= (ulong)section.Bytes.Length
          || !image.Imports.IsEmpty || image.Sections.Any(candidate => candidate.Name is ".interp" or ".dynamic"))
        throw Failure("validate ELF executable", -1, "the selected architecture and a static executable entry are required");

      return new([new(_output, "") { BinaryContent = bytes }], []);
    } finally {
      directory.Delete(true);
    }
  }

  internal static void Publish(string destination, byte[] bytes) {
    var staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try {
      File.WriteAllBytes(staging, bytes);
      if (OperatingSystem.IsLinux())
        File.SetUnixFileMode(staging, File.GetUnixFileMode(staging) | UnixFileMode.UserExecute);
      File.Move(staging, destination, overwrite: true);
    } finally {
      File.Delete(staging);
    }
  }

  private static ToolchainResolution Resolve(IToolchainResolver resolver, string name) {
    var resolution = resolver.Resolve(name);
    return resolution.Executable is not null ? resolution : throw new LinkedElfFailure(resolution.Problem!);
  }

  private static void Run(ISandbox sandbox, ToolchainResolution tool, string step, string path, IReadOnlyList<string> arguments) {
    StepResult result;
    try {
      result = StepLauncher.RunAsync(sandbox, tool, new(step, arguments, ReadOnlyMemory<byte>.Empty),
        path, RunLimits.Default, CancellationToken.None).GetAwaiter().GetResult();
    } catch (Win32Exception exception) {
      throw Failure(step, -1, exception.Message);
    }

    if (result.End != StepEnd.Exited || result.ExitCode != 0)
      throw Failure(step, result.ExitCode, result.End == StepEnd.Exited ? Encoding.UTF8.GetString(result.Stderr).Trim() : result.End.ToString());
  }

  private static LinkedElfFailure Failure(string step, int status, string reason)
    => new(Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, step, status) with { Cause = reason });

  private static string Start(bool wide) => (wide ? """
    .text
    .globl _start
    .type _start,@function
    _start:
      andq $-16, %rsp
      call polypiler_run
      movl %eax, %edi
      movl $60, %eax
      syscall
    .size _start, . - _start
    """ : """
    .text
    .globl _start
    .type _start,@function
    _start:
      andl $-16, %esp
      call polypiler_run
      movl %eax, %ebx
      movl $1, %eax
      int $0x80
    .size _start, . - _start
    """) + "\n";

  private sealed class ResolverScope(IToolchainResolver? previous) : IDisposable {
    public void Dispose() => _resolverOverride.Value = previous;
  }

}

internal sealed class LinkedElfFailure(Diagnostic problem) : Exception(problem.Message) {
  internal Diagnostic Problem { get; } = problem;
}
