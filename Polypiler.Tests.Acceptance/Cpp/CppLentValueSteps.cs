using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-lent-values.feature</c> (#3226, #3350, #3578, #3751): <c>polypiler translate</c>, then the
/// pinned g++ with every warning an error - on Linux with the sanitizers, which end a program that reads freed storage.
/// </summary>
[Binding, Scope(Feature = "A C++ parameter keeps what it was passed")]
public sealed class CppLentValueSteps : IDisposable {

  /// <summary>node v22 gives 3, 41, 11, 45, 1024, 7, 7, 9, 5, 13, 52 and 7 for the twelve functions.</summary>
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
    function addWords(a, b) { if (a < b) return b + a; return a + b; }
    /** @returns {int32} */
    export function digits() { const words = [1n << 700n]; return Number(clearFirst(words, words[0]) >> 690n); }
    /** @returns {int32} */
    export function word() { const words = [-5n, 12n]; return Number(addWords(clearFirst(words, words[0]), words[0] + words[1])); }
    /** @returns {int32} */
    export function unsigned64() { const words = [5n, 2n]; return Number(addWords(clearFirst(words, words[0]), words[0] + words[1])); }
    export class Link {
      /** @param {int32} size @param {Link|null} next */
      constructor(size, next) { /** @type {int32} */ this.size = size; /** @type {Link|null} */ this.next = next; }
    }
    export class Chain {
      constructor() {
        /** @type {Link} */ this.head = new Link(7, new Link(9, null));
        /** @type {function(int32): int32} */ this.hook = (/** @type {int32} */ value) => value + 1;
      }
      /** @param {Link} seen @returns {int32} */
      replace(seen) { this.head = new Link(2, null); return seen.size; }
      /** @param {Link|null} link @returns {int32} */
      adopt(link) { if (link === null) return 0; this.head = link; return link.size; }
      /** @param {function(int32): int32} hook @returns {int32} */
      rehook(hook) { this.hook = (/** @type {int32} */ value) => value + 2; return hook(4); }
      /** @returns {int32} */
      node() { return this.replace(this.head); }
      /** @returns {int32} */
      unlinked() { return this.adopt(this.head.next); }
      /** @returns {int32} */
      hooked() { return this.rehook(this.hook); }
    }
    /** @param {Link} link @returns {int32} */
    function sizeOf(link) { return link.size; }
    /** @returns {int32} */
    export function node() { const chain = new Chain(); return chain.node() + sizeOf(chain.head) - 2; }
    /** @returns {int32} */
    export function unlinked() { return new Chain().unlinked(); }
    /** @returns {int32} */
    export function hooked() { return new Chain().hooked(); }
    export class Rows {
      constructor() { /** @type {int32[][]} */ this.rows = [[5, 2], [3, 4]]; /** @type {int32[]} */ this.key = [6, 7]; }
      /** @param {int32[]} seen @returns {int32} */
      sum(seen) { const out = []; for (let i = 0; i < 2; i++) out.push(seen[i]); return out[0] + out[1]; }
      /** @param {int32[]} seen @returns {int32} */
      shrink(seen) { this.rows.pop(); this.rows.pop(); this.rows.push([9, 9]); return seen[0] * 10 + seen[1]; }
      /** @param {int32[]} seen @returns {int32} */
      last(seen) { return seen[1]; }
      /** @returns {int32} */
      summed() { return this.sum(this.key); }
      /** @returns {int32} */
      shrunk() { return this.shrink(this.rows[0]); }
      /** @returns {int32} */
      ended() { return this.last(this.key); }
    }
    export class LateRows extends Rows {
      constructor() { super(); }
      /** @param {int32[]} seen @returns {int32} */
      last(seen) { this.key = [1, 1]; return seen[1]; }
    }
    /** @returns {int32} */
    export function summed() { return new Rows().summed(); }
    /** @returns {int32} */
    export function shrunk() { return new Rows().shrunk(); }
    /** @returns {int32} */
    export function ended() { return new LateRows().ended(); }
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
