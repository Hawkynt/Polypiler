using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-held-receivers.feature</c> (#3297): <c>polypiler translate</c>, then the
/// pinned g++ with every warning an error - on Linux with the sanitizers, which end a program that reads freed storage.
/// </summary>
[Binding, Scope(Feature = "A C++ call holds the object it is made on")]
public sealed class CppHeldReceiverSteps : IDisposable {

  /// <summary>node v22 gives 72, 83, 94, 61 and 55 for the five functions.</summary>
  private const string Script = """
    export class Tree {
      /** @param {int32} size */
      constructor(size) { /** @type {int32} */ this.size = size; }
      /** @param {Holder} holder @returns {int32} */
      drop(holder) { holder.tree = new Tree(2); return this.size; }
      /** @param {Tree[]} list @returns {int32} */
      clear(list) { list[0] = new Tree(3); return this.size; }
      /** @returns {int32} */
      retire() { root = new Tree(4); return this.size; }
      /** @param {function(): void} change @returns {int32} */
      during(change) { change(); return this.size; }
      /** @returns {int32} */
      look() { return this.size; }
    }
    /** @type {Tree} */
    let root = new Tree(9);
    export class Holder {
      constructor() { /** @type {Tree} */ this.tree = new Tree(7); }
      /** @returns {int32} */
      run() { return this.tree.drop(this) * 10 + this.tree.look(); }
    }
    export class Bell {
      constructor() { /** @type {int32} */ this.rung = 1; const start = 4; /** @type {function(): int32} */ this.ring = () => { this.ring = () => 5; return start + this.rung; }; }
    }
    /** @returns {int32} */
    export function field() { return new Holder().run(); }
    /** @returns {int32} */
    export function element() { const list = [new Tree(8)]; return list[0].clear(list) * 10 + list[0].look(); }
    /** @returns {int32} */
    export function global() { return root.retire() * 10 + root.look(); }
    /** @returns {int32} */
    export function captured() { let tree = new Tree(6); return tree.during(() => { tree = new Tree(1); }) * 10 + tree.look(); }
    /** @returns {int32} */
    export function closure() { const bell = new Bell(); return bell.ring() * 10 + bell.ring(); }
    """;

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-receiver-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the JavaScript methods that replace what they were called through$")]
  public void TheScript() => File.WriteAllText(Path.Combine(this._folder, "receiver.js"), Script);

  [When("^they are translated to C\\+\\+(?: and compiled with g\\+\\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "receiver.js", "--from", "javascript", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^\"(.*)\" gives (\\d+)$")]
  public void Gives(string function, string value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"receiver.hpp\"\n#include <iostream>\n\nint main() {{ std::cout << receiver::{function}(); }}\n");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];
    var built = new ProcessRunner().Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", .. sanitizers, "-o", program, main, Path.Combine(this._folder, "out", "receiver.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, value)), run.StandardError);
  }

  [Then("^the source contains \"(.*)\"$")]
  public void Contains(string code) => Assert.That(File.ReadAllText(Path.Combine(this._folder, "out", "receiver.cpp")), Does.Contain(code));

}
