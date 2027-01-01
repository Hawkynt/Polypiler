using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Helpers for building verified IR modules, importing C# via <see cref="CSharpFrontend"/>,
/// compiling emitted C++17/C++20/C++23 code with <c>/usr/bin/g++ -Wall -Wextra -Werror</c>,
/// and verifying live native execution against <see cref="IrInterpreter.Call"/>.
/// </summary>
internal static class CppTestHarness {

  public static readonly CppProfile[] AllProfiles = [CppProfile.Cpp17, CppProfile.Cpp20, CppProfile.Cpp23];

  public static IrLocal L(string name, IrType type) => new(name, type);

  public static IrLocalRef R(IrLocal local) => new(local);

  public static IrConst C(IrType type, long value) => new(type, value);

  public static IrConst I(long value) => new(IrType.I32, value);

  public static IrConst U(ulong value) => new(IrType.U32, unchecked((long)value));

  public static IrConst I64(long value) => new(IrType.I64, value);

  public static IrConst U64(ulong value) => new(IrType.U64, unchecked((long)value));

  public static IrConst F32(float value) => new(IrType.F32, IrOperators.Bits(IrType.F32, value));

  public static IrConst F64(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  public static IrConst B(bool value) => new(IrType.Bool, value ? 1 : 0);

  public static IrBinary Bin(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right);

  public static IrBlock Block(params IrStmt[] statements) => new(statements);

  public static IrFunction Function(string name, IrType result, IrLocal[] parameters, params IrStmt[] body)
    => Function(name, true, result, parameters, body);

  public static IrFunction Function(string name, bool isPublic, IrType result, IrLocal[] parameters, params IrStmt[] body) {
    var declared = new List<IrLocal>();
    void AddLocal(IrLocal? local) {
      if (local is not null && !declared.Contains(local))
        declared.Add(local);
    }

    void Collect(IrStmt statement) {
      switch (statement) {
        case IrDeclare declaration:
          AddLocal(declaration.Local);
          break;
        case IrBlock block:
          foreach (var child in block.Statements)
            Collect(child);
          break;
        case IrIf conditional:
          Collect(conditional.Then);
          if (conditional.Else is { } otherwise)
            Collect(otherwise);
          break;
        case IrWhile loop:
          Collect(loop.Body);
          break;
        case IrDoWhile loop:
          Collect(loop.Body);
          break;
        case IrFor loop:
          Collect(loop.Body);
          Collect(loop.Step);
          break;
        case IrForEachCollection loop:
          AddLocal(loop.Element);
          AddLocal(loop.Value);
          Collect(loop.Body);
          break;
        case IrForEachSequence loop:
          AddLocal(loop.Element);
          Collect(loop.Body);
          break;
        case IrSwitch selection:
          foreach (var section in selection.Sections)
            Collect(section.Body);
          break;
        case IrTry trying:
          Collect(trying.Body);
          foreach (var handler in trying.Catches) {
            AddLocal(handler.Local);
            Collect(handler.Body);
          }
          if (trying.Finally is { } cleanup)
            Collect(cleanup);
          break;
        case IrUsing @using:
          AddLocal(@using.Resource);
          Collect(@using.Body);
          break;
      }
    }

    foreach (var stmt in body)
      Collect(stmt);
    return new IrFunction(name, isPublic, result, parameters, declared, new IrBlock(body));
  }

  public static IrModule ImportCSharp(string source) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  public static IrModule ImportShowcase(string fileName) {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Polypiler.slnx")))
      dir = dir.Parent;
    Assert.That(dir, Is.Not.Null, "Could not locate repository root containing Polypiler.slnx.");
    var path = Path.Combine(dir!.FullName, "docs", "showcase", fileName);
    var result = CSharpFrontend.Import(fileName, File.ReadAllText(path));
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  public static object? Eval(IrModule module, string function, params object[] arguments)
    => IrInterpreter.Call(module, function, arguments);

  public static IrModule Legalize(IrModule module, CppProfile profile)
    => CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);

  private static readonly Lazy<string?> _compiler = new(FindCompiler);

  /// <summary>The C++ compiler of this runner, <c>g++</c> or <c>clang++</c>, or null where there is none.</summary>
  public static string? Compiler => _compiler.Value;

  private static string? FindCompiler() {
    if (File.Exists("/usr/bin/g++"))
      return "/usr/bin/g++";

    foreach (var candidate in new[] { "g++", "clang++" }) {
      try {
        var check = RunProcess(candidate, ["--version"], Path.GetTempPath());
        if (check.ExitCode == 0)
          return candidate;
      } catch {
      }
    }

    return null;
  }

  /// <summary>
  /// Emits <paramref name="module"/> for <paramref name="profile"/>, compiles it together with
  /// <paramref name="driverCpp"/> using <c>g++</c>/<c>clang++ -std=c++XX -Wall -Wextra -Werror</c>,
  /// runs the resulting native executable, and returns its standard output with "\n" as line end. <paramref name="flags"/> are
  /// further options of the compiler.
  /// </summary>
  public static string CompileAndRun(IrModule module, CppProfile profile, string driverCpp, CppEmitOptions? options = null, string? companionCpp = null, string[]? flags = null) {
    var files = CppEmitter.Emit(module, profile, options);
    Assert.That(files, Has.Count.EqualTo(2));
    var compiler = _compiler.Value;
    if (compiler is null) {
      Assert.Ignore("No C++ compiler (g++/clang++) found on this runner.");
      return "";
    }

    var dir = Path.Combine(Path.GetTempPath(), "polypiler-cpp-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try {
      foreach (var file in files)
        File.WriteAllText(Path.Combine(dir, file.Path), file.Content);

      var cppFile = files.First(f => f.Path.EndsWith(".cpp", StringComparison.Ordinal)).Path;
      var driverPath = Path.Combine(dir, "driver.cpp");
      File.WriteAllText(driverPath, driverCpp);

      var stdFlag = profile.Standard switch {
        CppStandard.Cpp17 => "-std=c++17",
        CppStandard.Cpp20 => "-std=c++20",
        _ => "-std=c++23"
      };
      var exePath = Path.Combine(dir, OperatingSystem.IsWindows() ? "runner.exe" : "runner");
      var compilerArgs = new List<string> { stdFlag, "-Wall", "-Wextra", "-Werror", "-O1", "-o", exePath, Path.Combine(dir, cppFile), driverPath };
      compilerArgs.AddRange(flags ?? []);
      if (companionCpp is not null) {
        var companionPath = Path.Combine(dir, "companion.cpp");
        File.WriteAllText(companionPath, companionCpp);
        compilerArgs.Add(companionPath);
      }

      var compile = RunProcess(compiler, [.. compilerArgs], dir);
      if (compile.ExitCode != 0) {
        var hpp = files.First(f => f.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content;
        var cpp = files.First(f => f.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
        Assert.Fail($"g++ {stdFlag} failed (exit {compile.ExitCode}):\n{compile.StdErr}\n--- HPP ---\n{hpp}\n--- CPP ---\n{cpp}\n--- DRIVER ---\n{driverCpp}");
      }

      var run = RunProcess(exePath, [], dir);
      if (run.ExitCode != 0)
        Assert.Fail($"Native binary failed (exit {run.ExitCode}):\nSTDOUT:\n{run.StdOut}\nSTDERR:\n{run.StdErr}");

      // The text mode of Windows writes "\r\n" for each "\n" of the program.
      return run.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal);
    } finally {
      DeleteFolder(dir);
    }
  }

  /// <summary>
  /// Deletes the folder of a test. Windows holds an executable for a moment after its process ended, so the deletion is tried again;
  /// a folder that stays held is named in the output, as the clean-up has no say in the result of the test (#4651).
  /// </summary>
  /// <param name="folder">The folder; one that does not exist is no error.</param>
  /// <param name="log">Where a folder that stays is named; the output of the test if null.</param>
  public static void DeleteFolder(string folder, TextWriter? log = null) {
    try {
      RunDirectory.Delete(folder);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      (log ?? TestContext.Out).WriteLine($"The folder {folder} is left behind: {exception.Message}");
    }
  }

  /// <summary>Runs <see cref="CompileAndRun"/> across all three C++ standards (C++17, C++20, C++23).</summary>
  public static void CompileAndRunAllStandards(IrModule module, string driverCpp, Action<string>? assertOutput = null, CppEmitOptions? options = null, string? companionCpp = null) {
    foreach (var profile in AllProfiles) {
      var legalized = Legalize(module, profile);
      var stdout = CompileAndRun(legalized, profile, driverCpp, options, companionCpp);
      assertOutput?.Invoke(stdout);
    }
  }

  /// <summary>Compares functions of a number, by the interpreter and by C++, with .NET; AddressSanitizer reports their use of freed storage.</summary>
  /// <param name="program">The C# source of one static class.</param>
  /// <param name="name">The name of its header and namespace.</param>
  /// <param name="dotNet">What .NET gives: a line for each function, its name, a colon and a value for each number.</param>
  /// <param name="numbers">The numbers each function is called with.</param>
  /// <param name="standard">The C++ standard.</param>
  public static void GivesTheValuesOfDotNet(string program, string name, string dotNet, int[] numbers, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(program), profile);
    var expected = dotNet.ReplaceLineEndings("\n");
    var (calls, interpreted) = (new StringBuilder(), new StringBuilder());
    foreach (var function in expected.Split('\n').Select(line => line.Split(':')[0])) {
      calls.Append(CultureInfo.InvariantCulture, $"  show(\"{function}\", {name}::{CppNaming.Snake(function)});\n");
      interpreted.Append(function).Append(':');
      foreach (var n in numbers)
        interpreted.Append(' ').Append(Eval(module, function, n));
      interpreted.Append('\n');
    }

    var output = CompileAndRun(module, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>

      void show(const char* name, std::int32_t (*call)(std::int32_t)) {
        std::cout << name << ':';
        for (std::int32_t n : {{{string.Join(", ", numbers)}}})
          std::cout << ' ' << call(n);
        std::cout << '\n';
      }

      int main() {
      {{calls}}}
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.Multiple(() => {
      Assert.That(interpreted.ToString().TrimEnd(), Is.EqualTo(expected));
      Assert.That(output.TrimEnd(), Is.EqualTo(expected));
    });
  }

  private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, string[] arguments, string workingDir) {
    var psi = new ProcessStartInfo(fileName) {
      WorkingDirectory = workingDir,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      // The programs write UTF-8; without this, Windows reads it with the code page of the console.
      StandardOutputEncoding = Encoding.UTF8,
      StandardErrorEncoding = Encoding.UTF8,
      UseShellExecute = false
    };
    foreach (var arg in arguments)
      psi.ArgumentList.Add(arg);

    using var proc = Process.Start(psi)!;
    // Both at once: a compiler that fills the pipe of its errors waits for a reader.
    var stderr = proc.StandardError.ReadToEndAsync();
    var stdout = proc.StandardOutput.ReadToEnd();
    proc.WaitForExit();
    return (proc.ExitCode, stdout, stderr.GetAwaiter().GetResult());
  }

}
