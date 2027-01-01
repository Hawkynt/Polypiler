using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>
/// <see cref="WarmKotlinc"/> (#3799) against the command-line <c>kotlinc</c>: every entry of the jar byte for byte, every message and
/// exit code of a rejection, whatever the same JVM compiled before.
/// </summary>
[TestFixture, Layer("jvm"), Category("EndToEnd")]
[RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
public sealed class WarmKotlincTests {

  private const string One = "package a\n\nclass Shared(val n: Int) {\n  fun value(): Int = n + 1\n}\n\nfun first(): Int = Shared(1).value()\n";
  private const string Other = "package a\n\nclass Shared(val text: String) {\n  fun value(): String = text + \"!\"\n}\n\nfun second(): List<String> = listOf(1, 2).map { Shared(\"$it\").value() }\n";
  private const string Warns = "package a\n\nfun unused(s: String): Int = s!!.length\n";
  private const string Fails = "package a\n\nfun broken(): Int = missing + 1\n\nfun text(): String = 5\n";

  private static IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Source(string text)
    => new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["a/Unit.kt"] = Encoding.UTF8.GetBytes(text) };

  private static Dictionary<string, string> Entries(KotlincBuild build) {
    Assert.That(build.Jar, Is.Not.Null, build.Messages);
    using var archive = new ZipArchive(new MemoryStream(build.Jar!.Value.ToArray()));
    return archive.Entries.ToDictionary(entry => entry.FullName, entry => {
      using var bytes = new MemoryStream();
      using (var content = entry.Open())
        content.CopyTo(bytes);

      return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()));
    }, StringComparer.Ordinal);
  }

  private static void AssertSame(KotlincBuild warm, KotlincBuild cold, string what) {
    Assert.That(warm.Fallback, Is.Null, what);
    var (actual, expected) = (Entries(warm), Entries(cold));
    Assert.That(actual.Keys.Order(StringComparer.Ordinal), Is.EqualTo(expected.Keys.Order(StringComparer.Ordinal)), $"{what}: the entries of the jar");
    Assert.That(actual.Where(entry => expected[entry.Key] != entry.Value).Select(entry => entry.Key), Is.Empty, $"{what}: the entries of other bytes");
  }

  /// <summary>The major version of the class files of a build.</summary>
  private static int Version(KotlincBuild build) {
    using var archive = new ZipArchive(new MemoryStream(build.Jar!.Value.ToArray()));
    using var content = archive.GetEntry("a/Shared.class")!.Open();
    var head = new byte[8];
    content.ReadExactly(head);
    return head[7];
  }

  /// <summary>
  /// Test design 1 and 2: the jars the differential tests run, of the prototype fixtures, of the Kotlin fixtures and of the integer
  /// operations for a JVM target, against a build of the command line.
  /// </summary>
  [TestCase("prototype")]
  [TestCase("originals")]
  [TestCase("integers")]
  public async Task TheJarOfADifferentialTest_IsThatOfTheCommandLine(string build) {
    (IReadOnlyList<KotlinUnit> units, Task<ReadOnlyMemory<byte>> jar, IReadOnlyList<string> options) = build switch {
      "prototype" => ((IReadOnlyList<KotlinUnit>, Task<ReadOnlyMemory<byte>>, IReadOnlyList<string>))(KotlinDifferentialTests.Units, KotlinDifferentialTests.Jar, []),
      "originals" => (KotlinFrontendDifferentialTests.Originals, KotlinFrontendDifferentialTests.OriginalsJar, []),
      _ => ([KotlinDifferentialTests.NewestIntegers.Value.Unit], KotlinDifferentialTests.NewestIntegers.Value.Jar, KotlinProfile.Parse("kotlin2.4-jvm21").CompilerOptions)
    };
    var warm = new KotlincBuild(await jar, "", null);
    Assert.That(WarmKotlinc.Fallbacks, Is.Empty);
    AssertSame(warm, await WarmKotlinc.ColdAsync(KotlinDriver.Files(units), options), build);
  }

  /// <summary>
  /// Test design 3, 4, 5, 7 and 8: in one worker a source, another class of the same name, one that warns, one that fails, the first
  /// two again and the first once more as the fiftieth compilation; each as a command line that saw nothing before compiles it. The
  /// command line is here the one that compiles for a worker that does not start, which is tried once.
  /// </summary>
  [Test]
  public async Task CompilationsInARow_AreThoseOfTheCommandLine() {
    var starts = 0;
    using var commandLine = new WarmKotlinc(directory => {
      ++starts;
      return JvmWorker.StartKotlinc("polypiler-no-such-java", "none.jar", directory, TimeSpan.FromMinutes(1), []);
    });
    var cold = new Dictionary<string, KotlincBuild>(StringComparer.Ordinal);
    foreach (var source in (string[])[One, Other, Warns, Fails]) {
      cold[source] = await commandLine.BuildAsync(Source(source), []);
      Assert.That((cold[source].Fallback, starts), Is.EqualTo((cold[One].Fallback, 1)));
    }

    Assert.That(cold[One].Fallback, Does.Contain("polypiler-no-such-java"));
    Assert.That(cold[Warns].Messages, Does.Contain("warnings found and -Werror specified"));
    Assert.That(cold[Fails].Messages, Does.Contain("a/Unit.kt:3:21: error: ").And.Contain("a/Unit.kt:5:22: error: ").And.Contain("exited with 1"));

    using var compiler = new WarmKotlinc(WarmKotlinc.StartWorker);
    int? process = null;
    foreach (var source in (string[])[One, Other, Warns, Fails, One, Other]) {
      var warm = await compiler.BuildAsync(Source(source), []);
      if (cold[source].Jar is null)
        Assert.That((warm.Jar, warm.Fallback, warm.Messages.Trim()), Is.EqualTo(((ReadOnlyMemory<byte>?)null, (string?)null, cold[source].Messages.Trim())));
      else
        AssertSame(warm, cold[source], source);

      process ??= compiler.ProcessId;
    }

    for (var index = 7; index < 50; ++index)
      await compiler.BuildAsync(Source(index % 5 == 0 ? Fails : $"package a\n\nfun f{index}(): Int = {index}\n"), []);

    var fiftieth = await compiler.BuildAsync(Source(One), []);
    AssertSame(fiftieth, cold[One], "the fiftieth");
    Assert.That(Version(fiftieth), Is.EqualTo(52), "the JVM target of no option is 1.8");
    Assert.That(compiler.ProcessId, Is.EqualTo(process), "one worker compiled all of them");
  }

  /// <summary>Test design 6: another JVM target than that of the other tests has a worker of its own.</summary>
  [Test]
  public async Task AJvmTarget_IsThatOfTheCommandLine() {
    string[] options = ["-jvm-target", "17"];
    var warm = await WarmKotlinc.CompileAsync(Source(Other), options);
    AssertSame(warm, await WarmKotlinc.ColdAsync(Source(Other), options), "-jvm-target 17");
    Assert.That(Version(warm), Is.EqualTo(61));
  }

  /// <summary>Test design 8: a worker killed while it compiles; the command line compiles, the reason is given and the next compilation has a worker again.</summary>
  [Test]
  public async Task AKilledWorker_IsReplacedByTheCommandLine() {
    using var compiler = new WarmKotlinc(WarmKotlinc.StartWorker);
    // The first compilation of a worker takes seconds, so it is still at it.
    var running = compiler.BuildAsync(Source(One), []);
    while (compiler.ProcessId is null && !running.IsCompleted)
      await Task.Delay(20);

    await Task.Delay(300);
    var process = compiler.ProcessId!.Value;
    using (var worker = Process.GetProcessById(process))
      worker.Kill();

    var build = await running;
    Assert.That(build.Fallback, Does.StartWith("the JVM worker ended with exit code"));
    Assert.That(Entries(build), Does.ContainKey("a/Shared.class"));
    var next = await compiler.BuildAsync(Source(One), []);
    Assert.That(next.Fallback, Is.Null);
    Assert.That(compiler.ProcessId, Is.Not.EqualTo(process));
  }

  /// <summary>A jar that is no Kotlin compiler ends the worker before its first answer.</summary>
  [Test]
  public void AJarWithoutTheCompiler_StartsNoWorker() {
    var java = Path.Combine(KotlinDriver.Commands.JdkHome!, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
    Assert.That(() => JvmWorker.StartKotlinc(java, "none.jar", Path.GetTempPath(), TimeSpan.FromMinutes(1), []),
      Throws.TypeOf<JvmWorkerFailure>().With.Message.Contains("org.jetbrains.kotlin.cli.common.CLICompiler"));
  }

}
