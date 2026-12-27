using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>The steps of <c>tests/features/lang/cpp/be-cpp-owned-construction.feature</c> (#3281): <c>polypiler translate</c>, then the pinned g++ with every warning an error.</summary>
[Binding, Scope(Feature = "A C++ constructor runs on an object that is owned and of its own class")]
public sealed class CppOwnedConstructionSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-owned-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the JavaScript class \"(.*)\" whose derived class overrides (nothing|setup)$")]
  public void TheClass(string constructor, string overridden) => File.WriteAllText(Path.Combine(this._folder, "trees.js"), $$"""
    export class Leaf {
      /** @param {Tree} tree @param {int32} id */
      constructor(tree, id) { this.tree = tree; this.id = id; }
    }
    export class Tree {
      {{constructor.Replace("this.root", "/** @type {Leaf|null} */ this.root", StringComparison.Ordinal).Replace("this.next =", "/** @type {int32} */ this.next =", StringComparison.Ordinal)}}
      /** @returns {Leaf} */
      grow() { this.next = this.next + 1; return new Leaf(this, this.next); }
      /** @returns {void} */
      setup() { this.next = 1; }
      /** @returns {int32} */
      sum() { return this.root === null ? this.next : this.root.tree.next * 10 + this.root.id; }
    }
    export class Oak extends Tree {
      constructor() { super(); }
      {{(overridden == "setup" ? "/** @returns {void} */\n  setup() { this.next = 9; }" : "")}}
    }
    /** @returns {int32} */
    export function run() { return new Oak().sum(); }
    """);

  [When("^it is translated to C\\+\\+(?: and compiled with g\\+\\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "trees.js", "--from", "javascript", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the program prints (\\d+)$")]
  public void Prints(string value) {
    var built = this.Build("std::cout << trees::run();");
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([Path.Combine(this._folder, "main")], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, value)));
  }

  [Then("^g\\+\\+ refuses a caller that makes a Tree without its factory$")]
  public void RefusesTheCaller() {
    // The same file with the factory builds, so the other calls are what is refused.
    var built = this.Build("std::cout << trees::Tree::make()->sum();");
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    foreach (var around in new[] { "std::make_shared<trees::Tree>();", "trees::Tree tree({});", "trees::Tree tree{trees::Tree::ply_unmade{}};" })
      Assert.That(this.Build(around).ExitCode, Is.Not.Zero, around);
  }

  [Then("^the header declares \"(.*)\" and no \"(.*)\"$")]
  public void Declares(string declared, string absent)
    => Assert.That(File.ReadAllText(Path.Combine(this._folder, "out", "trees.hpp")), Does.Contain(declared).And.Not.Contain(absent));

  private ProcessResult Build(string statement) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var main = Path.Combine(this._folder, "out", "main.cpp");
    File.WriteAllText(main, $"#include \"trees.hpp\"\n#include <iostream>\n#include <memory>\n\nint main() {{\n  {statement}\n}}\n");
    return new ProcessRunner().Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", Path.Combine(this._folder, "main"), main, Path.Combine(this._folder, "out", "trees.cpp")], TimeSpan.FromMinutes(2));
  }

}
