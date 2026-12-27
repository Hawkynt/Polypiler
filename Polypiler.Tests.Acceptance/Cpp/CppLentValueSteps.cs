using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-lent-values.feature</c> (#3226, #3350): <c>polypiler translate</c>, then the
/// pinned g++ with every warning an error - on Linux with the sanitizers, which end a program that reads freed storage.
/// </summary>
[Binding, Scope(Feature = "A C++ parameter keeps what it was passed")]
public sealed class CppLentValueSteps : IDisposable {

  /// <summary>node v22 gives 3, 41, 11, 45, 1024 and 7 for the six functions.</summary>
  private const string Script = """
    export class Node {
      /** @param {string} name */
      constructor(name) { /** @type {string} */ this.name = name; /** @type {int32[]} */ this.data = [5, 6]; this.reads = 0; }
      /** @param {string} seen @returns {int32} */
      swap(seen) { this.name = 'x'; return seen.length; }
      /** @param {string} read @returns {int32} */
      look(read) { this.reads = this.reads + 1; return read.length; }
      /** @returns {int32} */
      run() { return this.swap(this.name) + this.look(this.name) - 1; }
    }
    export class Tree {
      constructor() { /** @type {Node} */ this.head = new Node('a name longer than the buffer of a string'); }
      /** @param {string} seen @returns {int32} */
      drop(seen) { this.head = new Node('b'); return seen.length; }
      /** @param {int32[]} seen @returns {int32} */
      dropData(seen) { this.head = new Node('b'); return seen[0] + seen[1]; }
      /** @returns {int32} */
      name() { return this.drop(this.head.name); }
      /** @returns {int32} */
      data() { return this.dropData(this.head.data); }
    }
    /** @param {string[]} list @param {string} seen @returns {int32} */
    function grow(list, seen) { for (let i = 0; i < 40; i++) list.push('more'); return seen.length; }
    /** @returns {int32} */
    export function field() { return new Node('abc').run(); }
    /** @returns {int32} */
    export function object() { return new Tree().name(); }
    /** @returns {int32} */
    export function array() { return new Tree().data(); }
    /** @returns {int32} */
    export function element() { const list = ['an element longer than the buffer of a string']; return grow(list, list[0]); }
    /** @param {bigint[]} words @param {bigint} seen @returns {bigint} */
    function clearFirst(words, seen) { words[0] = 0n; return seen; }
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function addWords(a, b) { return a + b; }
    /** @returns {int32} */
    export function digits() { const words = [1n << 700n]; return Number(clearFirst(words, words[0]) >> 690n); }
    /** @returns {int32} */
    export function word() { const words = [5n, 2n]; return Number(addWords(clearFirst(words, words[0]), words[0] + words[1])); }
    """;

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-lent-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the JavaScript functions that replace what they were passed$")]
  public void TheScript() => File.WriteAllText(Path.Combine(this._folder, "lent.js"), Script);

  [When("^they are translated to C\\+\\+(?: and compiled with g\\+\\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "lent.js", "--from", "javascript", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^\"(.*)\" gives (\\d+)$")]
  public void Gives(string function, string value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"lent.hpp\"\n#include <iostream>\n\nint main() {{ std::cout << lent::{function}(); }}\n");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];
    var built = new ProcessRunner().Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", .. sanitizers, "-o", program, main, Path.Combine(this._folder, "out", "lent.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, value)), run.StandardError);
  }

  [Then("^the header declares \"(.*)\"$")]
  public void Declares(string declaration) => Assert.That(File.ReadAllText(Path.Combine(this._folder, "out", "lent.hpp")), Does.Contain(declaration));

  [Then("^the source contains \"(.*)\"$")]
  public void Contains(string definition) => Assert.That(File.ReadAllText(Path.Combine(this._folder, "out", "lent.cpp")), Does.Contain(definition));

}
