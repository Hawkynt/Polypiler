using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-static-arrays.feature</c> (#2982, #3008): the class javac writes, and its translation, both run by java.</summary>
[Binding, Scope(Feature = "Static arrays of a class file")]
public sealed class JvmStaticArraySteps {

  private string _source = "";
  private string _java = "";
  private string _translated = "";
  private byte[] _jar = [];
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  [Given("^a Java class with static arrays made by functions with constant arguments$")]
  public void MadeByFunctions() => this._source = """
    public class Made {
      static final int[] PLAIN = make();
      static final int[] SCALED = scaled(4, 2.5, "ab");
      static final byte[] BYTES = bytes((byte) -3, true, 5000000000L);
      static int[] make() { return new int[] { 5, 6, 7 }; }
      static int[] scaled(int n, double f, String s) { int[] r = new int[n]; for (int i = 0; i < n; i++) r[i] = (int) (i * f) + s.length(); return r; }
      static byte[] bytes(byte first, boolean up, long step) { byte[] r = new byte[8]; for (int i = 0; i < 8; i++) r[i] = (byte) (up ? first + i * step : first); return r; }
      public static int sum() {
        int s = 0;
        for (int i = 0; i < PLAIN.length; i++) s = s * 31 + PLAIN[i];
        for (int i = 0; i < SCALED.length; i++) s = s * 31 + SCALED[i];
        for (int i = 0; i < BYTES.length; i++) s = s * 31 + BYTES[i];
        return s;
      }
    }
    """;

  [Given("^a Java class whose static array TABLE is (.*)$")]
  public void Unreadable(string value) {
    var members = value switch {
      "set in a branch" => "static int[] TABLE; static { if (LIMIT > 2) TABLE = new int[] { 1 }; }",
      "set twice" => "static int[] TABLE; static { TABLE = new int[] { 1 }; LIMIT = TABLE[0]; TABLE = new int[] { 2 }; }",
      "computed in a static block" => "static int[] TABLE; static { int[] t = new int[4]; for (int i = 0; i < 4; i++) t[i] = i * i; TABLE = t; }",
      _ => "static int[] TABLE = make(); static int[] make() { return new int[] { LIMIT }; }"
    };
    this._source = $"public class Made {{ static int LIMIT = 3; {members} public static int first() {{ return TABLE[0]; }} }}";
  }

  [When("^its class file is translated to JVM bytecode$")]
  public void Translated() => this.Translate(false);

  [When("^its class file is translated to JVM bytecode and run$")]
  public void TranslatedAndRun() => this.Translate(true);

  private void Translate(bool run) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-static-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "Made.java"), this._source);
      File.WriteAllText(Path.Combine(work, "Harness.java"), "public class Harness { public static void main(String[] args) { System.out.println(Made.sum()); } }\n");
      Succeeds("javac", ["Made.java"], work);
      var imported = JvmFrontend.Import("Made.class", File.ReadAllBytes(Path.Combine(work, "Made.class")));
      this._diagnostics = imported.Diagnostics;
      if (!run)
        return;

      Assert.That(imported.Diagnostics, Is.Empty);
      this._java = Succeeds("java", ["-XX:-UsePerfData", "-cp", ".", "Harness.java"], work);
      var jar = JvmEmitter.Emit(imported.Module!).Single();
      this._jar = jar.BinaryContent!;
      File.WriteAllBytes(Path.Combine(work, "translated.jar"), this._jar);
      this._translated = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", "translated.jar", "Harness.java"], work);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output.Trim();
  }

  [Then("^the translation returns what java returns$")]
  public void AsJava() => Assert.That(this._translated, Is.EqualTo(this._java).And.Not.Empty);

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string message) {
    Assert.That(this._diagnostics, Has.Count.EqualTo(1));
    Assert.That((this._diagnostics[0].Code, this._diagnostics[0].Message), Is.EqualTo((code, message)));
  }

  [Then("^the central directory of the jar gives every entry the external attributes 0x([0-9A-F]{8})$")]
  public void Attributes(string attributes) {
    // APPNOTE.TXT §4.3.16: the end record has the number of the entries at 10 and the offset of the directory at 16; §4.3.12: an entry
    // has the lengths of its name, extra field and comment at 28, 30 and 32 and its external attributes at 38.
    var end = this._jar.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(this._jar.AsSpan(end + 10));
    var at = BinaryPrimitives.ReadInt32LittleEndian(this._jar.AsSpan(end + 16));
    var found = new List<string>();
    for (var i = 0; i < count; ++i) {
      var entry = this._jar.AsSpan(at);
      found.Add(BinaryPrimitives.ReadUInt32LittleEndian(entry[38..]).ToString("X8"));
      at += 46 + BinaryPrimitives.ReadUInt16LittleEndian(entry[28..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]);
    }

    Assert.That(found, Has.Count.GreaterThanOrEqualTo(2).And.All.EqualTo(attributes));
  }

}
