using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Commands;

/// <summary>
/// <c>polypiler-tooling test focus [--root &lt;dir&gt;] [--base &lt;ref&gt;] [--changed &lt;file&gt;] [--layer &lt;name&gt;] [--print-filter | --run]</c>,
/// the local tier of the test model: the focused selection (<see cref="FocusSelection"/>) of the paths
/// that differ from the merge base of <c>--base</c> (<c>origin/main</c> by default) and <c>HEAD</c>,
/// uncommitted and untracked files included, or of the paths <c>--changed</c> lists one per line.
/// Without an option it prints the <c>dotnet test</c> command line; <c>--print-filter</c> prints the
/// filter alone, <c>--run</c> runs the command. Every notice goes to standard error.
/// </summary>
public static class TestCommand {

  /// <summary>The verb the command is invoked by.</summary>
  public const string Verb = "test";

  /// <summary>The base of the comparison when <c>--base</c> is not given.</summary>
  public const string DefaultBase = "origin/main";

  /// <summary>The solution the tests run in.</summary>
  public const string Solution = "Polypiler.slnx";

  /// <summary>Runs the arguments that follow the verb in the process's current directory, with git, the toolchains and <c>dotnet test</c> of this machine.</summary>
  /// <param name="args">The arguments after <see cref="Verb"/>.</param>
  /// <param name="output">Receives what the command prints.</param>
  /// <param name="error">Receives the notices, the problems and the refusal of a command line.</param>
  /// <returns>0 on success, 1 for an input that cannot be read or a failed test run, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    => Run(args, output, error, Environment.CurrentDirectory, new GitProcess(), null, RunInConsole);

  /// <summary>Runs the arguments that follow the verb.</summary>
  /// <param name="args">The arguments after <see cref="Verb"/>.</param>
  /// <param name="output">Receives what the command prints.</param>
  /// <param name="error">Receives the notices, the problems and the refusal of a command line.</param>
  /// <param name="currentDirectory">The directory relative paths are resolved against.</param>
  /// <param name="git">Runs git.</param>
  /// <param name="available">Whether a toolchain is usable here; <see langword="null"/> probes the lock of the repository.</param>
  /// <param name="runTests">Runs a command line in a directory and returns its exit code; <c>--run</c> calls it.</param>
  /// <param name="locate">
  /// Makes the locator that probes the lock where <paramref name="available"/> is <see langword="null"/>: the environment, the
  /// processes and the platform it finds a toolchain with (#2780); <see langword="null"/> takes those of this machine.
  /// </param>
  /// <returns>0 on success, 1 for an input that cannot be read or a failed test run, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, string currentDirectory, GitProcess git, Func<string, bool>? available, Func<IReadOnlyList<string>, string, int> runTests,
    Func<ToolchainLock, ToolchainLocator>? locate = null) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    ArgumentNullException.ThrowIfNull(git);
    ArgumentNullException.ThrowIfNull(runTests);
    if (args.Count == 0 || args[0] != "focus")
      return Usage(error, args.Count == 0 ? "test needs 'focus'" : $"unknown test command '{args[0]}'");

    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 1; index < args.Count; ++index) {
      var name = args[index];
      if (name is not ("--root" or "--base" or "--changed" or "--layer" or "--print-filter" or "--run"))
        return Usage(error, $"unknown option '{name}'");

      var value = "";
      if (name is not ("--print-filter" or "--run")) {
        if (index + 1 == args.Count)
          return Usage(error, $"option '{name}' requires a value");
        value = args[++index];
      }

      if (!options.TryAdd(name, value))
        return Usage(error, $"option '{name}' is given more than once");
    }

    if (options.ContainsKey("--print-filter") && options.ContainsKey("--run"))
      return Usage(error, "test focus takes '--print-filter' or '--run', not both");
    if (options.ContainsKey("--base") && options.ContainsKey("--changed"))
      return Usage(error, "test focus takes '--base <ref>' or '--changed <file>', not both");

    var root = Path.GetFullPath(Path.Combine(currentDirectory, options.GetValueOrDefault("--root", ".")));
    try {
      var (layers, problems) = CiLayer.LoadAll(root);
      if (problems.Count > 0)
        return Report(problems.Select(CiDiagnostics.Render), error);

      var layer = options.GetValueOrDefault("--layer");
      if (layer is not null && layers.All(candidate => candidate.Name != layer))
        return Report([CiDiagnostics.Render(CiDiagnostics.InconsistentWith($"unknown layer '{layer}'"))], error);

      var changed = options.TryGetValue("--changed", out var file)
        ? ReadChanged(Path.Combine(currentDirectory, file), file)
        : Changed(git, root, options.GetValueOrDefault("--base", DefaultBase), error);
      var result = FocusSelection.Select(root, changed, layers, layer, available ?? Probe(root, locate ?? (toolchains => new ToolchainLocator(toolchains, new ProcessRunner()))));
      foreach (var notice in result.Notices)
        error.WriteLine($"{Program.Name}: notice: {notice}");

      string[] command = ["dotnet", "test", Solution, "-c", "Release", "--filter", result.Filter];
      if (options.ContainsKey("--print-filter")) {
        output.WriteLine(result.Filter);
        return Program.Success;
      }

      if (!options.ContainsKey("--run")) {
        output.WriteLine(string.Join(' ', command.Select(Quote)));
        return Program.Success;
      }

      error.WriteLine($"{Program.Name}: running {string.Join(' ', command.Select(Quote))}");
      return runTests(command, root) == 0 ? Program.Success : Program.Failure;
    } catch (CiEnvironmentException exception) {
      return Report([CiDiagnostics.Render(exception.Diagnostic)], error);
    }
  }

  /// <summary>
  /// The paths that differ between the merge base of a revision and <c>HEAD</c>, and those the working tree
  /// changes or adds. The commits are compared as trees; the working tree through <c>git status</c> with
  /// the repository's own line-ending settings, because <see cref="GitProcess"/> turns
  /// <c>core.autocrlf</c> off, which on a Windows checkout would count every file as changed.
  /// </summary>
  private static string[] Changed(GitProcess git, string root, string revision, TextWriter error) {
    GitResult mergeBase;
    try {
      mergeBase = git.Run(root, "merge-base", "--end-of-options", revision, "HEAD");
    } catch (CorpusException exception) {
      throw new CiEnvironmentException(CiDiagnostics.Unreadable(revision, exception.Diagnostics[0].Message));
    }

    if (!mergeBase.Succeeded)
      throw new CiEnvironmentException(CiDiagnostics.Unreadable(revision, mergeBase.Error.Length == 0 ? "no merge base with HEAD" : mergeBase.Error));

    var commit = Encoding.UTF8.GetString(mergeBase.Output).Trim();
    var committed = Encoding.UTF8.GetString(git.Run(root, "diff", "--name-only", "--no-renames", "-z", commit, "HEAD").Output);
    var status = new ProcessRunner().Run([git.Executable, "-C", root, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--no-renames"], GitProcess.DefaultTimeout);
    string[] paths = [.. committed.Split('\0', StringSplitOptions.RemoveEmptyEntries), .. status.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry[3..])];
    paths = [.. paths.Distinct(StringComparer.Ordinal)];
    error.WriteLine($"{Program.Name}: notice: {paths.Length} changed paths against {commit[..Math.Min(12, commit.Length)]}, the merge base of {revision} and HEAD");
    return paths;
  }

  private static string[] ReadChanged(string path, string file) {
    if (!File.Exists(path))
      throw new CiEnvironmentException(CiDiagnostics.Unreadable(file, "the file does not exist"));

    return File.ReadAllLines(path);
  }

  /// <summary>Whether a toolchain of the repository's lock is found at its pinned version by the locator <paramref name="locate"/> makes.</summary>
  private static Func<string, bool> Probe(string root, Func<ToolchainLock, ToolchainLocator> locate) {
    ToolchainLock toolchains;
    try {
      toolchains = ToolchainLock.Load(Path.Combine(root, ToolchainLock.RepositoryPath));
    } catch (ToolchainLockException exception) {
      throw new CiEnvironmentException(CiDiagnostics.Unreadable(ToolchainLock.RepositoryPath, exception.Diagnostics[0].Message));
    }

    var locator = locate(toolchains);
    return key => toolchains.TryGet(key, out _) && locator.Probe(key).Status == ToolchainStatus.Ok;
  }

  private static string Quote(string argument) => argument.Any(character => character is ' ' or '|' or '&' or '(' or ')' or '!' or '~' or '"') ? $"\"{argument}\"" : argument;

  /// <summary>Runs a command with the console of this process, in a directory, and waits for it; <c>--run</c> runs <c>dotnet test</c> so.</summary>
  /// <param name="command">The executable, then its arguments, passed as they are.</param>
  /// <param name="directory">The working directory.</param>
  /// <returns>The exit code.</returns>
  public static int RunInConsole(IReadOnlyList<string> command, string directory) {
    ArgumentNullException.ThrowIfNull(command);
    var info = new ProcessStartInfo(command[0]) { UseShellExecute = false, WorkingDirectory = directory };
    foreach (var argument in command.Skip(1))
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    process.WaitForExit();
    return process.ExitCode;
  }

  private static int Report(IEnumerable<string> lines, TextWriter error) {
    foreach (var line in lines)
      error.WriteLine(line);
    return Program.Failure;
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
