using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-shared-arrays.feature</c> (#3206, #3209): <c>polypiler
/// translate</c> from JavaScript, the build with every warning an error - on Linux with the sanitizers of
/// addresses and of undefined behaviour as well - and the run.
/// </summary>
[Binding, Scope(Feature = "C++ backend: arrays that are shared or null")]
public sealed class CppSharedArraySteps : IDisposable {

  private const string Script = """
    export class Holder {
      constructor() {
        /** @type {uint8[]} */
        this.buffer = [];
        /** @type {uint8[]|null} */
        this.key = null;
        /** @type {string|null} */
        this.label = null;
      }

      /** @param {uint8[]|null} key */
      setKey(key) {
        if (!key) {
          this.key = null;
          return;
        }
        this.key = key;
      }

      /** @param {uint8[]} data */
      feed(data) {
        const buffer = this.buffer;
        for (let i = 0; i < data.length; i++)
          buffer.push(data[i]);
      }

      /** @returns {uint8[]} */
      take() {
        const taken = this.buffer;
        this.buffer = [];
        taken.push(9);
        return taken;
      }

      /** @returns {uint32} */
      count() { return this.buffer.length; }

      /** @param {string|null} label */
      setLabel(label) { this.label = label; }

      /** @returns {string} */
      text() { return this.label === null ? 'none' : this.label; }

      /** @returns {uint32} */
      first() { return this.key === null ? 255 : this.key[0]; }
    }

    /** @returns {uint32} */
    export function fields() {
      const holder = new Holder();
      const start = [1, 2, 3];
      holder.feed(start);
      const taken = holder.take();
      const next = [4];
      holder.feed(next);
      const left = holder.count();
      return taken.length * 10 + left;
    }

    /** @returns {uint32} */
    export function keys() {
      const holder = new Holder();
      const before = holder.first();
      const key = [5, 6];
      holder.setKey(key);
      key[0] = 7;
      const during = holder.first();
      holder.setKey(null);
      const after = holder.first();
      return before * 1000 + during * 100 + after;
    }

    /** @returns {uint32} */
    export function rows() {
      /** @type {uint8[][]} */
      const table = [];
      /** @type {uint8[]} */
      const row = [1, 2];
      table.push(row);
      table.push(row);
      table[0][1] = 8;
      return table[1][1] * 10 + row[1];
    }

    /** @param {boolean} named @returns {string} */
    export function labels(named) {
      const holder = new Holder();
      if (named)
        holder.setLabel('key');
      return holder.text() + '!';
    }

    /** @param {uint8[]|null} data @returns {uint32} */
    export function second(data) {
      if (data === null)
        return 0;
      return data[1];
    }

    /** @param {boolean} missing @returns {uint32} */
    export function element(missing) {
      /** @type {uint8[]|null} */
      const data = missing ? null : [3, 4];
      return data[1];
    }
    """;

  /// <summary>A call in C++ and what node v22.24.0 gives for it.</summary>
  private static readonly (string Call, string Value)[] _calls = [
    ("fields()", "41"), ("keys()", "255955"), ("rows()", "88"), ("labels(true)", "key!"), ("labels(false)", "none!"),
    ("second(nullptr)", "0"), ("second(std::make_shared<std::vector<std::uint8_t>>(std::vector<std::uint8_t>{1, 2}))", "2"), ("element(false)", "4")
  ];

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-shared-arrays-").FullName;
  private string _source = "";
  private string _profile = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  private string Output => Path.Combine(this._folder, "out");

  [Given("^the JavaScript functions over shared and null arrays$")]
  public void TheScript() {
    this._source = Path.Combine(this._folder, "shared.js");
    File.WriteAllText(this._source, Script);
  }

  [Given("^the Cipher file \"(.*)\" of the small corpus$")]
  public void TheCipherFile(string file)
    => this._source = Path.Combine([PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini", .. file.Split('/')]);

  [When("^(?:they are|it is) translated to C\\+\\+ for \"(.*)\"$")]
  public void Translate(string profile) {
    this._profile = profile;
    var (code, _, error) = CppAcceptanceTests.RunPolypiler("translate", this._source, "--from", "javascript", "--to", "cpp", "--profile", profile, "--output", this.Output);
    Assert.That(code, Is.Zero, error);
  }

  [Then("^the program g\\+\\+ builds of them prints what node gave$")]
  public void PrintsWhatNodeGave()
    => Assert.That(this.Run($"{string.Join("\n  ", Array.ConvertAll(_calls, entry => $"std::cout << shared::{entry.Call} << '\\n';"))}"),
      Is.EqualTo(string.Join("\n", Array.ConvertAll(_calls, entry => entry.Value))));

  [Then("^reading an element of null throws \"(.*)\"$")]
  public void Throws(string message)
    => Assert.That(this.Run("try { (void)shared::element(true); } catch (const std::runtime_error& error) { std::cout << error.what(); }"), Is.EqualTo(message));

  [Then("^the program g\\+\\+ builds of it finds (\\d+) algorithms and the check sum (\\d+) of 1, 2 and 4$")]
  public void FindsTheAlgorithms(string count, string sum)
    => Assert.That(this.Run("""
      const auto& algorithms = *xorsum::ply_g_algorithms;
        const auto instance = algorithms.at(0)->create_instance(false);
        instance->feed({1, 2, 4});
        std::cout << algorithms.size() << ' ' << instance->result().at(0);
      """), Is.EqualTo(count + " " + sum));

  /// <summary>Builds the translation, which the program includes to reach its registry, with a main function around the statements, and runs it.</summary>
  private string Run(string statements) {
    var compiler = CppAcceptanceTests.FindCppCompiler();
    if (compiler is null)
      Assert.Ignore("No g++/clang++ compiler on PATH.");

    var name = Path.GetFileNameWithoutExtension(this._source);
    var driver = Path.Combine(this.Output, "driver.cpp");
    File.WriteAllText(driver, $$"""
      #include "{{name}}.cpp"
      #include <iostream>
      #include <memory>
      #include <stdexcept>
      #include <vector>
      int main() {
        {{statements}}
      }
      """);
    var program = Path.Combine(this.Output, OperatingSystem.IsWindows() ? "shared.exe" : "shared");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];
    var built = CppAcceptanceTests.RunProcess(compiler!, this.Output, [
      "-std=" + this._profile["cpp/".Length..].Replace("cpp", "c++", StringComparison.Ordinal), "-Wall", "-Wextra", "-Werror", "-O1", .. sanitizers,
      "-o", program, driver
    ]);
    Assert.That(built.ExitCode, Is.Zero, built.Stderr);
    var run = CppAcceptanceTests.RunProcess(program, this.Output);
    Assert.That(run.ExitCode, Is.Zero, run.Stderr);
    return run.Stdout.ReplaceLineEndings("\n").TrimEnd('\n');
  }

}
