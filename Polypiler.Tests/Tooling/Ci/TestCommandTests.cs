using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tooling;
using Polypiler.Tooling.Commands;
using Polypiler.Tests.Tooling.Toolchains;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Ci;

/// <summary><c>polypiler-tooling test focus</c>: command line, the changed paths from git or a file, output and exit codes.</summary>
[TestFixture]
public sealed class TestCommandTests {

  private const string FocusedCore = "schema: 1\nlayer: core\ntoolchains: [dotnet-sdk]\nos: [ubuntu-latest]\npaths: [\"**\"]\nalways: true\npush: focus\nfocus: [\"FullyQualifiedName~Polypiler.Tests.Architecture.\"]\n";

  private const string Structural = "(FullyQualifiedName~Polypiler.Tests.Architecture.)&TestCategory!=Sweep&TestCategory!=UnderLoad";

  private static readonly GitProcess _git = new();

  private sealed record Invocation(int ExitCode, string Output, string Error, IReadOnlyList<string>? Command, string? Directory);

  private static Invocation Invoke(string currentDirectory, IReadOnlyList<string> args, Func<string, bool>? available = null, int testExitCode = 0, GitProcess? git = null) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    IReadOnlyList<string>? command = null;
    string? directory = null;
    var exitCode = TestCommand.Run(args, output, error, currentDirectory, git ?? _git, available ?? (_ => true), (line, folder) => {
      command = line;
      directory = folder;
      return testExitCode;
    });
    return new(exitCode, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"), command, directory);
  }

  private static CiTree Tree() {
    var tree = new CiTree();
    tree.Write("tooling/ci/layers/core.yaml", FocusedCore)
      .Write("Polypiler.Tests/Frontends/Kotlin/KotlinTests.cs", "")
      .Write("Polypiler.Core.Frontends.Kotlin/Polypiler.Core.Frontends.Kotlin.csproj", "")
      .Write("Polypiler.Core.Backends.Rust/Polypiler.Core.Backends.Rust.csproj", "");
    return tree;
  }

  private static void Git(string root, params string[] args) {
    string[] identity = ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "init.defaultBranch=main"];
    var result = _git.Run(root, [.. identity, .. args]);
    Assert.That(result.Succeeded, Is.True, result.Error);
  }

  /// <summary>Test design 6: every command line the command refuses.</summary>
  [TestCase(new string[0], "test needs 'focus'")]
  [TestCase(new[] { "all" }, "unknown test command 'all'")]
  [TestCase(new[] { "focus", "--fast" }, "unknown option '--fast'")]
  [TestCase(new[] { "focus", "--base" }, "option '--base' requires a value")]
  [TestCase(new[] { "focus", "--run", "--run" }, "option '--run' is given more than once")]
  [TestCase(new[] { "focus", "--layer", "core", "--layer", "core" }, "option '--layer' is given more than once")]
  [TestCase(new[] { "focus", "--print-filter", "--run" }, "test focus takes '--print-filter' or '--run', not both")]
  [TestCase(new[] { "focus", "--base", "main", "--changed", "x" }, "test focus takes '--base <ref>' or '--changed <file>', not both")]
  public void CommandLineNotUnderstood_IsAUsageError(string[] args, string message) {
    var result = Invoke(CiTesting.Tree("audit-ok"), args);
    Assert.That((result.ExitCode, result.Output, result.Error), Is.EqualTo((2, "", $"polypiler-tooling: error PLY0003: {message}\n")));
  }

  /// <summary>Test design 1: the changed paths of a file, the filter alone.</summary>
  [Test]
  public void Changed_PrintFilter_PrintsTheFilterOnly() {
    using var tree = Tree();
    tree.Write("changed.txt", "Polypiler.Core.Frontends.Kotlin/A.cs\n");
    var result = Invoke(tree.Root, ["focus", "--changed", "changed.txt", "--print-filter"]);
    Assert.That((result.ExitCode, result.Output, result.Error, result.Command), Is.EqualTo((0, "(FullyQualifiedName~Polypiler.Tests.Frontends.Kotlin.|FullyQualifiedName~Polypiler.Tests.Architecture.)&TestCategory!=Sweep&TestCategory!=UnderLoad\n", "", (IReadOnlyList<string>?)null)));
  }

  [Test]
  public void Changed_NoOption_PrintsTheCommandLine_AndTheNotices() {
    using var tree = Tree();
    tree.Write("changed.txt", "Polypiler.Core.Backends.Rust/A.cs\n");
    var result = Invoke(tree.Root, ["focus", "--changed", "changed.txt"], available: _ => false);
    Assert.That(result.ExitCode, Is.EqualTo(0));
    Assert.That(result.Output, Is.EqualTo($"dotnet test Polypiler.slnx -c Release --filter \"{Structural}&TestCategory!=Layer.rust\"\n"));
    Assert.That(result.Error, Is.EqualTo("polypiler-tooling: notice: no test folder belongs to the project 'Polypiler.Core.Backends.Rust'; the push tier and the train run its tests\n"
      + "polypiler-tooling: notice: layer 'rust' skipped: toolchain 'rust' not found here at its pinned version; the push tier runs it\n"));
  }

  /// <summary>Test design 1: <c>--run</c> runs the command in the repository root and passes its outcome on.</summary>
  [TestCase(0, 0)]
  [TestCase(1, 1)]
  [TestCase(3, 1)]
  public void Run_RunsDotnetTest_InTheRoot(int testExitCode, int expected) {
    using var tree = Tree();
    tree.Write("changed.txt", "");
    var result = Invoke(tree.Root, ["focus", "--changed", "changed.txt", "--run"], testExitCode: testExitCode);
    Assert.That((result.ExitCode, result.Directory), Is.EqualTo((expected, Path.GetFullPath(tree.Root))));
    Assert.That(result.Command, Is.EqualTo(new[] { "dotnet", "test", "Polypiler.slnx", "-c", "Release", "--filter", Structural }));
    Assert.That(result.Error, Does.EndWith($"polypiler-tooling: running dotnet test Polypiler.slnx -c Release --filter \"{Structural}\"\n"));
  }

  [Test]
  public void Layer_RestrictsTheFilterToTheLayer() {
    using var tree = Tree();
    tree.Write("changed.txt", "Polypiler.Core.Frontends.Kotlin/A.cs\n");
    var result = Invoke(tree.Root, ["focus", "--changed", "changed.txt", "--layer", "core", "--print-filter"], available: _ => throw new AssertionException("probed"));
    Assert.That(result.Output, Is.EqualTo("(FullyQualifiedName~Polypiler.Tests.Frontends.Kotlin.|FullyQualifiedName~Polypiler.Tests.Architecture.)&(TestCategory!~Layer.|TestCategory=Layer.core)&TestCategory!=Sweep&TestCategory!=UnderLoad\n"));
  }

  /// <summary>Test design 6: an unknown layer, an invalid layer file, a missing list.</summary>
  [Test]
  public void Layer_Unknown_IsReported() {
    var result = Invoke(CiTesting.Tree("audit-ok"), ["focus", "--layer", "nope"]);
    Assert.That((result.ExitCode, result.Output, result.Error), Is.EqualTo((1, "", "polypiler-tooling: error PLY0075: unknown layer 'nope'\n")));
  }

  [Test]
  public void InvalidLayerFile_IsReported() {
    using var tree = new CiTree();
    tree.Write("tooling/ci/layers/core.yaml", "schema: 1\n");
    var result = Invoke(tree.Root, ["focus", "--changed", "changed.txt"]);
    Assert.That((result.ExitCode, result.Output), Is.EqualTo((1, "")));
    Assert.That(result.Error, Does.StartWith("polypiler-tooling: error PLY0075: tooling/ci/layers/core.yaml: "));
  }

  [Test]
  public void Changed_FileMissing_IsAnEnvironmentError() {
    var result = Invoke(CiTesting.Tree("audit-ok"), ["focus", "--changed", "nowhere.txt"]);
    Assert.That((result.ExitCode, result.Output, result.Error), Is.EqualTo((1, "", "polypiler-tooling: error PLY0004: 'nowhere.txt' cannot be read: the file does not exist\n")));
  }

  /// <summary>
  /// Test design 1 and 2: committed, uncommitted and untracked changes since the merge base all count; the base's own later commits do not.
  /// The Kotlin frontend selects every backend folder (#3641), which holds Backends/Rust: the notice counts the untracked file.
  /// </summary>
  [Test]
  public void Git_ChangedSinceTheMergeBase_CommittedUncommittedAndUntracked() {
    using var tree = Tree();
    tree.Write("Polypiler.Tests/Backends/Rust/RustTests.cs", "").Write("Polypiler.Tests/Frontends/Go/GoTests.cs", "").Write("README.md", "a\n");
    Git(tree.Root, "init", "--quiet");
    Git(tree.Root, "add", "--all");
    Git(tree.Root, "commit", "--quiet", "-m", "base");
    Git(tree.Root, "switch", "--quiet", "-c", "work");
    tree.Write("Polypiler.Core.Frontends.Kotlin/Lexer.cs", "class Lexer {}\n");
    Git(tree.Root, "add", "--all");
    Git(tree.Root, "commit", "--quiet", "-m", "kotlin");
    Git(tree.Root, "switch", "--quiet", "main");
    tree.Write("Polypiler.Tests/Frontends/Go/GoTests.cs", "changed on main\n");
    Git(tree.Root, "commit", "--quiet", "-am", "main moves on");
    Git(tree.Root, "switch", "--quiet", "work");
    tree.Write("README.md", "b\n").Write("Polypiler.Tests/Backends/Rust/New.cs", "");

    var result = Invoke(tree.Root, ["focus", "--base", "main", "--print-filter"]);
    Assert.That(result.ExitCode, Is.EqualTo(0), result.Error);
    Assert.That(result.Output, Is.EqualTo("(FullyQualifiedName~Polypiler.Tests.Frontends.Kotlin.|FullyQualifiedName~Polypiler.Tests.Backends.|FullyQualifiedName~Polypiler.Tests.Architecture.)&TestCategory!=Sweep&TestCategory!=UnderLoad\n"));
    Assert.That(result.Error, Does.Match(@"^polypiler-tooling: notice: 3 changed paths against [0-9a-f]{12}, the merge base of main and HEAD\n"));
  }

  /// <summary>
  /// A checkout whose line endings git converts - every Windows runner's - is no change: only the file
  /// whose content changed counts, though every file on disk ends its lines differently from its blob.
  /// </summary>
  [Test]
  public void Git_LineEndingsOfTheCheckout_AreNoChange() {
    using var tree = Tree();
    tree.Write("Polypiler.Tests/Backends/Rust/RustTests.cs", "class RustTests {}\n").Write("Polypiler.Core.Frontends.Kotlin/Lexer.cs", "class Lexer {}\n");
    Git(tree.Root, "init", "--quiet");
    Git(tree.Root, "config", "core.autocrlf", "true");
    Git(tree.Root, "add", "--all");
    Git(tree.Root, "commit", "--quiet", "-m", "base");
    tree.Delete("Polypiler.Tests/Backends/Rust/RustTests.cs").Delete("Polypiler.Core.Frontends.Kotlin/Lexer.cs");
    Assert.That(TestCommand.RunInConsole(["git", "checkout", "--", "."], tree.Root), Is.Zero, "with the repository's core.autocrlf, which GitProcess overrides");
    Assert.That(File.ReadAllText(Path.Combine(tree.Root, "Polypiler.Tests", "Backends", "Rust", "RustTests.cs")), Is.EqualTo("class RustTests {}\r\n"), "checked out as Windows would");
    tree.Write("Polypiler.Core.Frontends.Kotlin/Lexer.cs", "class Lexer { }\r\n");
    var result = Invoke(tree.Root, ["focus", "--base", "main", "--print-filter"]);
    Assert.That(result.Output, Is.EqualTo("(FullyQualifiedName~Polypiler.Tests.Frontends.Kotlin.|FullyQualifiedName~Polypiler.Tests.Backends.|FullyQualifiedName~Polypiler.Tests.Architecture.)&TestCategory!=Sweep&TestCategory!=UnderLoad\n"));
    Assert.That(result.Error, Does.Contain(": notice: 1 changed paths against "));
  }

  /// <summary>Test design 7: an unknown base, a history without a merge base, a folder that is no repository, no git at all.</summary>
  [Test]
  public void Git_UnknownBase_IsAnEnvironmentError() {
    using var tree = Tree();
    Git(tree.Root, "init", "--quiet");
    Git(tree.Root, "commit", "--quiet", "--allow-empty", "-m", "base");
    var result = Invoke(tree.Root, ["focus", "--base", "origin/nowhere"]);
    Assert.That((result.ExitCode, result.Output), Is.EqualTo((1, "")));
    Assert.That(result.Error, Does.StartWith("polypiler-tooling: error PLY0004: 'origin/nowhere' cannot be read: "));
  }

  [Test]
  public void Git_UnrelatedHistory_HasNoMergeBase() {
    using var tree = Tree();
    Git(tree.Root, "init", "--quiet");
    Git(tree.Root, "commit", "--quiet", "--allow-empty", "-m", "base");
    Git(tree.Root, "switch", "--quiet", "--orphan", "other");
    Git(tree.Root, "commit", "--quiet", "--allow-empty", "-m", "other");
    var result = Invoke(tree.Root, ["focus", "--base", "main"]);
    Assert.That((result.ExitCode, result.Error), Is.EqualTo((1, "polypiler-tooling: error PLY0004: 'main' cannot be read: no merge base with HEAD\n")));
  }

  [Test]
  public void Git_Missing_IsAnEnvironmentError() {
    using var tree = Tree();
    var result = Invoke(tree.Root, ["focus"], git: new GitProcess(Path.Combine(tree.Root, "no-such-git"), TimeSpan.FromSeconds(10)));
    Assert.That((result.ExitCode, result.Output), Is.EqualTo((1, "")));
    Assert.That(result.Error, Does.StartWith("polypiler-tooling: error PLY0004: 'origin/main' cannot be read: "));
  }

  /// <summary>
  /// <c>test focus --print-filter</c> of a change to the Rust backend in a fixture, with no probe given, so that the lock of the
  /// repository is probed by the locator <paramref name="locate"/> makes, or by this machine's where it is <see langword="null"/>.
  /// </summary>
  private static (int ExitCode, string Output, string Error) Probed(string fixture, Func<ToolchainLock, ToolchainLocator>? locate) {
    using var tree = new CiTree(fixture);
    tree.Write("changed.txt", "Polypiler.Core.Backends.Rust/A.cs\n");
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = TestCommand.Run(["focus", "--changed", "changed.txt", "--print-filter"], output, error, tree.Root, _git, null, (_, _) => 0, locate);
    return (exitCode, output.ToString().ReplaceLineEndings("\n"), error.ToString());
  }

  /// <summary>
  /// A locator over a PATH of one scratch folder, which holds <c>rustc</c> where <paramref name="answer"/> is given, and a runner
  /// that answers its version command with it: what the probe finds is the test's, never the machine's (#2780).
  /// </summary>
  private static Func<ToolchainLock, ToolchainLocator> OnPath(ScratchFolder folder, string? answer) {
    if (answer is not null)
      folder.File(Path.Combine("path", "rustc"));

    var environment = new Dictionary<string, string> { ["PATH"] = Path.Combine(folder.Path, "path") };
    return toolchains => new ToolchainLocator(toolchains, new ScriptedRunner(answer ?? ""), name => environment.GetValueOrDefault(name), "linux", TimeSpan.FromSeconds(30));
  }

  private const string WithoutRust = "(TestCategory=Layer.core)&TestCategory!=Sweep&TestCategory!=UnderLoad&TestCategory!=Layer.rust\n";

  /// <summary>Test design 5, error path and boundary: a rustc the PATH lacks, or one of another version than the lock pins, counts as missing and skips the layer.</summary>
  [TestCase(null, TestName = "Probe_ToolchainNotOnThePath_IsMissing")]
  [TestCase("rustc 1.98.0 (abcdef123 2026-05-01)", TestName = "Probe_ToolchainOfAnotherVersion_IsMissing")]
  public void Probe_ToolchainNotPinnedHere_IsMissing(string? answer) {
    using var folder = new ScratchFolder();
    var (exitCode, output, error) = Probed("audit-ok", OnPath(folder, answer));
    Assert.That((exitCode, output), Is.EqualTo((0, WithoutRust)));
    Assert.That(error, Does.Contain("layer 'rust' skipped: toolchain 'rust' not found here"));
  }

  /// <summary>Test design 5, happy path: the rustc the lock pins, found on the PATH, keeps the layer and gives no notice.</summary>
  [Test]
  public void Probe_ToolchainPinnedHere_KeepsTheLayer() {
    using var folder = new ScratchFolder();
    var (exitCode, output, error) = Probed("audit-ok", OnPath(folder, "rustc 1.99.0 (abcdef123 2026-05-01)"));
    Assert.That((exitCode, output), Is.EqualTo((0, "(TestCategory=Layer.core|TestCategory=Layer.rust)&TestCategory!=Sweep&TestCategory!=UnderLoad\n")));
    Assert.That(error, Does.Not.Contain("skipped"));
  }

  /// <summary>Test design 5, equivalence class: a toolchain the lock lacks is missing on any machine, through the locator of this one.</summary>
  [Test]
  public void Probe_ToolchainTheLockLacks_IsMissingOnAnyMachine() {
    var (exitCode, output, error) = Probed("audit-unknown-toolchain", null);
    Assert.That((exitCode, output), Is.EqualTo((0, WithoutRust)));
    Assert.That(error, Does.Contain("layer 'rust' skipped: toolchain 'cargo' not found here"));
  }

  [Test]
  public void Probe_LockMissing_IsAnEnvironmentError() {
    using var tree = new CiTree();
    tree.Delete("tooling/toolchains.lock").Write("changed.txt", "");
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(TestCommand.Run(["focus", "--changed", "changed.txt"], output, error, tree.Root, _git, null, (_, _) => 0), Is.EqualTo(1));
    Assert.That(error.ToString(), Does.StartWith("polypiler-tooling: error PLY0004: 'tooling/toolchains.lock' cannot be read: "));
  }

  [Test]
  public void NullArguments_AreRefused() {
    using var output = new StringWriter();
    Assert.That(() => TestCommand.Run(null!, output, output, ".", _git, null, (_, _) => 0), Throws.ArgumentNullException);
    Assert.That(() => TestCommand.Run([], null!, output, ".", _git, null, (_, _) => 0), Throws.ArgumentNullException);
    Assert.That(() => TestCommand.Run([], output, null!, ".", _git, null, (_, _) => 0), Throws.ArgumentNullException);
    Assert.That(() => TestCommand.Run([], output, output, ".", null!, null, (_, _) => 0), Throws.ArgumentNullException);
    Assert.That(() => TestCommand.Run([], output, output, ".", _git, null, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Program_DispatchesTheVerb_AndListsIt() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run(["test"], output, error), Is.EqualTo(2));
    Assert.That(error.ToString(), Does.Contain("test needs 'focus'"));
    using var usage = new StringWriter();
    Program.Run([], usage, error);
    Assert.That(usage.ToString(), Does.Contain("polypiler-tooling test focus [--root <dir>]"));
  }

  [Test]
  public void RunInConsole_RunsTheProcessInTheDirectory_AndReturnsItsExitCode() {
    using var tree = new CiTree();
    Assert.That(TestCommand.RunInConsole(["git", "--version"], tree.Root), Is.EqualTo(0));
    Assert.That(TestCommand.RunInConsole(["git", "--no-such-option"], tree.Root), Is.Not.EqualTo(0));
    Assert.That(() => TestCommand.RunInConsole(null!, tree.Root), Throws.ArgumentNullException);
  }

}
