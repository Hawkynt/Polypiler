using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-bigint-words.feature</c> (#3224): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "BigInt words in a long on the JVM")]
public sealed class JvmBigIntWordSteps {

  private IrModule? _module;
  private string _printed = "";
  private string[] _methods = [];
  private string _code = "";

  // Splitmix64 by Sebastiano Vigna (public domain); the values of the scenarios are those of node for this text.
  [Given("^the JavaScript module of a splitmix64 step written with BigInt helpers$")]
  public void Mixer() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function xor(a, b) { let word = a; word = word ^ b; return word; }
    /** @param {bigint} value @param {number} count @returns {bigint} */
    function shift(value, count) { let word = value; word = word >> BigInt(count); return word; }
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function times(a, b) { let word = a & M; word = (word * b) & M; return word; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = (BigInt(text) + 0x9E3779B97F4A7C15n) & M;
      z = times(xor(z, shift(z, 30)), 0xBF58476D1CE4E5B9n);
      z = times(xor(z, shift(z, 27)), 0x94D049BB133111EBn);
      return xor(z, shift(z, 31)).toString();
    }
    """);

  [Given("^the JavaScript module of a factorial written with BigInt$")]
  public void Factorial() => this.Import("""
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function times(a, b) { let product = a; product = product * b; return product; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let product = 1n;
      for (let i = 2n; i <= BigInt(text); i++) product = times(product, i);
      return product.toString();
    }
    """);

  [Given("^the JavaScript module of a mixer whose helper cuts products to 64 bits$")]
  public void Cutting() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} value @returns {bigint} */
    function cut(value) { let word = value & M; word = word ^ (word >> 32n); return word; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = BigInt(text);
      z = cut(z * 0xBF58476D1CE4E5B9n + 0x9E3779B97F4A7C15n);
      z = cut(z * 0x94D049BB133111EBn - 1n);
      return z.toString();
    }
    """);

  [Given("^the JavaScript module of a mixer that is exported and called by the module itself$")]
  public void Exported() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} value @returns {bigint} */
    export function mix(value) { let word = value; word = ((word ^ (word >> 30n)) * 0xBF58476D1CE4E5B9n) & M; word = word ^ (word >> 27n); return word; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = BigInt(text) & M;
      z = mix((z + 0x9E3779B97F4A7C15n) & M);
      z = mix(z ^ 5n);
      return z.toString();
    }
    """);

  [Given("^the JavaScript module of a factorial whose product is exported$")]
  public void ExportedProduct() => this.Import("""
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    export function times(a, b) { let product = a; product = product * b; return product; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let product = 1n;
      for (let i = 2n; i <= BigInt(text); i++) product = times(product, i);
      return product.toString();
    }
    """);

  [Given("^the JavaScript module of an exported round over an array of BigInt that a function makes$")]
  public void Rounds() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint[]} v @param {bigint} x */
    export function round(v, x) {
      v[0] = (v[0] + v[1] + x) & M;
      v[1] = v[1] ^ v[0];
      v[1] = ((v[1] >> 24n) | (v[1] << 40n)) & M;
    }
    /** @param {string} text @returns {string} */
    export function run(text) {
      const v = [];
      for (let i = 0; i < 2; i++) v[i] = (BigInt(text) + BigInt(i)) & M;
      for (let i = 0; i < 12; i++) round(v, BigInt(i));
      return (v[0] ^ v[1]).toString();
    }
    """);

  [Given("^the JavaScript module of an array of powers of BigInt$")]
  public void Powers() => this.Import("""
    /** @param {string} text @returns {string} */
    export function run(text) {
      const powers = [BigInt(text)];
      for (let i = 1; i < 18; i++) powers[i] = powers[i - 1] * BigInt(text);
      return powers[17].toString();
    }
    """);

  [Given("^the JavaScript module of a mixer whose helper takes the high half of a product$")]
  public void Halving() => this.Import("""
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} value @returns {bigint} */
    function half(value) { let high = value; high = high >> 64n; return high; }
    /** @param {string} text @returns {string} */
    export function run(text) {
      let z = BigInt(text);
      z = half(z * 0xBF58476D1CE4E5B9n);
      return z.toString();
    }
    """);

  private void Import(string source) {
    var imported = JavaScriptFrontend.Import("Words.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = JvmEmitter.Legalize(imported.Module! with { Name = "Words" }, () => PrecomputedImplementations.Module);
  }

  [When("^it is translated to JVM bytecode and run by java with ([0-9]+)$")]
  public void Run(string argument) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-bigint-words-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"),
        $"public class Harness {{ public static void main(String[] args) {{ System.out.println(Words.run(\"{argument}\")); }} }}\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
      // The methods of the module, without the helpers of the backend.
      this._code = Succeeds("javap", ["-p", "-c", "Words.class"], work);
      this._methods = [.. Succeeds("javap", ["-p", "Words.class"], work).Split('\n').Select(line => line.Trim()).Where(line => line.Contains('(', StringComparison.Ordinal) && !line.Contains('$', StringComparison.Ordinal))];
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java prints ([0-9]+)$")]
  public void Prints(string expected) => Assert.That(this._printed, Is.EqualTo(expected));

  [Then("^the methods \"(.+)\", \"(.+)\" and \"(.+)\" of the class take and give \"(.+)\"$")]
  public void Take(string first, string second, string third, string type) {
    foreach (var name in new[] { first, second, third })
      Assert.That(this._methods.Single(line => line.Contains($" {name}(", StringComparison.Ordinal)), Does.Contain($"{type} {name}({type}"));
  }

  [Then("^the method \"(.+)\" of the class takes \"(.+)\"$")]
  public void Takes(string name, string type) => Assert.That(this._methods.Single(line => line.Contains($" {name}(", StringComparison.Ordinal)), Does.Contain($" {name}({type})"));

  [Then("^the module calls \"(.+)\", which takes \"(.+)\"$")]
  public void Calls(string name, string type) {
    Assert.That(this._code, Does.Contain($" {name}({type})"));
    Assert.That(this._code.Split('\n').Where(line => line.Contains("invokestatic", StringComparison.Ordinal) && line.Contains($"Method {name}:", StringComparison.Ordinal)), Is.Not.Empty);
  }

  [Then("^no method of the class takes or gives \"(.+)\"$")]
  public void TakesNone(string type) => Assert.That(this._methods, Is.Not.Empty.And.None.Contains(type));

}
