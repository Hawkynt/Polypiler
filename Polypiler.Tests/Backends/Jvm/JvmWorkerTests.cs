using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The <see cref="JvmWorker"/> (#3450): a harness finds in it what a <c>java</c> of its own gives, and one that
/// fails, hangs or ends the JVM fails only its own request.
/// </summary>
[TestFixture]
public sealed class JvmWorkerTests {

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-jvm-worker-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  /// <summary>Writes a harness into a directory of its own and gives it, with the arguments that compile it.</summary>
  private (string Directory, string[] Javac) Harness(string body, string members = "") {
    var directory = Path.Combine(this._directory, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var file = Path.Combine(directory, "Harness.java");
    File.WriteAllText(file, $"public class Harness {{\n{members}\npublic static void main(String[] args) throws Exception {{\n{body}\n}}\n}}\n");
    return (directory, ["-encoding", "UTF-8", "-cp", directory, file]);
  }

  private JvmRun Run(JvmWorker worker, string body, string members = "") {
    var (directory, javac) = this.Harness(body, members);
    return worker.Request("Harness", directory, javac);
  }

  /// <summary>Test design 1: classes of the same name, one process, statics that start over.</summary>
  [Test, Category("Slow")]
  public void EveryHarness_GetsItsOwnClasses() {
    using var worker = JvmWorker.Start();
    var runs = new[] { "first", "second" }.Select(name => this.Run(worker, $"System.out.print(\"{name} \" + ++runs + \" \" + ProcessHandle.current().pid());", "static int runs;")).ToList();
    Assert.That(runs.Select(run => (run.ExitCode, run.Errors)), Is.All.EqualTo((0, "")));
    Assert.That(runs.Select(run => run.Output[..run.Output.LastIndexOf(' ')]), Is.EqualTo(new[] { "first 1", "second 1" }));
    Assert.That(runs.Select(run => run.Output.Split(' ')[^1]).Distinct().Count(), Is.EqualTo(1));
  }

  /// <summary>Test design 2: without a main class the sources are compiled and nothing runs.</summary>
  [Test, Category("Slow")]
  public void WithoutAMainClass_OnlyCompiles() {
    var (directory, javac) = this.Harness("System.out.print(1);", "static class Inner { }");
    using var worker = JvmWorker.Start();
    Assert.That(worker.Request(null, "", javac), Is.EqualTo(new JvmRun(0, "", "")));
    Assert.That(Directory.GetFiles(directory, "*.class").Select(Path.GetFileName), Is.EquivalentTo(new[] { "Harness.class", "Harness$Inner.class" }));
  }

  /// <summary>Test design 3: what a harness changes in the process is back for the next one.</summary>
  [Test, Category("Slow")]
  public void WhatAHarnessChanges_IsBackForTheNext() {
    const string Show = """
      System.out.print(System.getProperty("os.name") + "|" + System.getProperty("added") + "|" + java.util.Locale.getDefault() + "|"
        + java.util.Locale.getDefault(java.util.Locale.Category.FORMAT) + "|" + java.util.TimeZone.getDefault().getID() + "|" + System.in.read());
      """;
    using var worker = JvmWorker.Start();
    var before = this.Run(worker, Show);
    var changing = this.Run(worker, """
      System.setProperty("os.name", "Changed");
      System.setProperty("added", "1");
      java.util.Locale.setDefault(new java.util.Locale.Builder().setLanguage("tr").setRegion("TR").build());
      java.util.TimeZone.setDefault(java.util.TimeZone.getTimeZone("Asia/Tokyo"));
      """ + Show + """
      System.setOut(null);
      System.setErr(null);
      """);
    Assert.That(changing, Is.EqualTo(new JvmRun(0, "Changed|1|tr_TR|tr_TR|Asia/Tokyo|-1", "")));
    Assert.That(before.Output, Does.Contain("|null|").And.EndsWith("|-1"));
    Assert.That(this.Run(worker, Show), Is.EqualTo(before));
  }

  /// <summary>Test design 4: nothing, more than a pipe holds on both streams, and text outside of ASCII.</summary>
  [Test, Category("Slow")]
  public void Outputs_AreComplete() {
    using var worker = JvmWorker.Start();
    Assert.That(this.Run(worker, ""), Is.EqualTo(new JvmRun(0, "", "")));
    var filled = new string('x', 65537);
    Assert.That(this.Run(worker, "System.out.print(\"x\".repeat(65537)); System.err.print(\"x\".repeat(65537));"), Is.EqualTo(new JvmRun(0, filled, filled)));
    Assert.That(this.Run(worker, "System.out.print(\"Grüße 𝄞\"); System.err.print(\"é\");"), Is.EqualTo(new JvmRun(0, "Grüße 𝄞", "é")));
  }

  /// <summary>Test design 5: the classes are verified, also one of a type error no compiler writes.</summary>
  [Test, Category("Slow")]
  public void AClassTheVerifierRefuses_Fails() {
    var x = L("x", IrType.I32);
    var file = JvmEmitter.Emit(new("Broken", [Function("Same", IrType.I32, [x], new IrReturn(R(x)))]), null, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Single();
    var bytes = file.GetBytes().ToArray();
    // iload_0; ireturn
    var code = bytes.AsSpan().IndexOf(new byte[] { 0x1A, 0xAC });
    Assert.That(code, Is.Positive);
    var (directory, javac) = this.Harness("System.out.print(Broken.Same(7));");
    using var worker = JvmWorker.Start();
    File.WriteAllBytes(Path.Combine(directory, file.Path), bytes);
    Assert.That(worker.Request("Harness", directory, javac), Is.EqualTo(new JvmRun(0, "7", "")));
    // iload_0; areturn
    bytes[code + 1] = 0xB0;
    File.WriteAllBytes(Path.Combine(directory, file.Path), bytes);
    var refused = worker.Request("Harness", directory, javac);
    Assert.That((refused.ExitCode, refused.Output), Is.EqualTo((1, "")));
    Assert.That(refused.Errors, Does.StartWith("java.lang.VerifyError: "));
  }

  /// <summary>Test design 6 and 7: an exception out of main, and a source that does not compile and therefore does not run.</summary>
  [Test, Category("Slow")]
  public void AFailure_HasTheTextOfTheJdk() {
    using var worker = JvmWorker.Start();
    var thrown = this.Run(worker, "System.out.print(1); if (args.length == 0) throw new IllegalStateException(\"wrong\");");
    Assert.That((thrown.ExitCode, thrown.Output), Is.EqualTo((1, "1")));
    Assert.That(thrown.Errors, Does.StartWith("java.lang.IllegalStateException: wrong").And.Contain("at Harness.main(Harness.java:4)"));

    var refused = this.Run(worker, "System.out.print(1); int x = \"\";");
    Assert.That((refused.ExitCode, refused.Output), Is.EqualTo((1, "")));
    Assert.That(refused.Errors, Does.Contain("Harness.java:4: "));
    Assert.That(worker.IsAlive, Is.True);
  }

  /// <summary>Test design 8 and 10: a harness that ends the JVM or writes past <c>System.out</c> stops its worker, the next request gets another.</summary>
  [TestCase("System.err.println(\"bye\"); Runtime.getRuntime().halt(3);", "ended with exit code 3")]
  [TestCase("System.exit(3);", "ended with exit code 3")]
  [TestCase("new java.io.FileOutputStream(java.io.FileDescriptor.out).write(\"stray\".getBytes());", "wrote past System.out: stray")]
  [Category("Slow")]
  public void AHarnessThatBreaksTheWorker_FailsAlone(string body, string message) {
    var (directory, javac) = this.Harness(body);
    Assert.That(() => JvmWorker.Run("Harness", directory, javac), Throws.TypeOf<JvmWorkerFailure>().With.Message.EndsWith(message).Or.Message.Contains(message + ":"));
    var (next, nextJavac) = this.Harness("System.out.print(2);");
    Assert.That(JvmWorker.Run("Harness", next, nextJavac), Is.EqualTo(new JvmRun(0, "2", "")));

    using var worker = JvmWorker.Start();
    Assert.That(() => worker.Request("Harness", directory, javac), Throws.TypeOf<JvmWorkerFailure>());
    Assert.That(worker.IsAlive, Is.False);
    Assert.That(() => worker.Request("Harness", next, nextJavac), Throws.TypeOf<JvmWorkerFailure>().With.Message.Contains("has stopped"));
  }

  /// <summary>Test design 9: a harness without an end is stopped at the limit.</summary>
  [Test, Category("Slow")]
  public void AnEndlessHarness_IsStoppedAtTheLimit() {
    using var worker = JvmWorker.Start(timeout: TimeSpan.FromSeconds(2));
    Assert.That(() => this.Run(worker, "while (args.length == 0) Thread.onSpinWait();"), Throws.TypeOf<JvmWorkerFailure>().With.Message.Contains("did not end within 2 s"));
    Assert.That(worker.IsAlive, Is.False);
  }

  /// <summary>Test design 11: no such java.</summary>
  [Test]
  public void AMissingJava_IsNamed() {
    var java = Path.Combine(this._directory, "no-java");
    Assert.That(() => JvmWorker.Start(java), Throws.TypeOf<JvmWorkerFailure>().With.Message.Contains($"'{java}' is required"));
  }

  /// <summary>A request for the JDK of one java never gets a worker of another, idle ones included.</summary>
  [Test]
  public void AWorkerOfAnotherJava_IsNotTaken() {
    var java = Path.Combine(this._directory, "no-java");
    var (directory, javac) = this.Harness("System.out.print(1);");
    Assert.That(JvmWorker.Run("Harness", directory, javac).Output, Is.EqualTo("1"));
    Assert.That(() => JvmWorker.RunOn(java, "Harness", directory, javac), Throws.TypeOf<JvmWorkerFailure>().With.Message.Contains($"'{java}' is required"));
  }

  /// <summary>Test design 12: requests at the same time do not mix.</summary>
  [Test, Category("Slow")]
  public void RequestsAtTheSameTime_KeepTheirOutputs() {
    var harnesses = Enumerable.Range(0, 8).Select(index => this.Harness($"for (int i = 0; i < 200; i++) {{ System.out.print({index}); Thread.yield(); }}")).ToList();
    var outputs = new string[harnesses.Count];
    Parallel.For(0, harnesses.Count, new() { MaxDegreeOfParallelism = 4 }, index => outputs[index] = JvmWorker.Run("Harness", harnesses[index].Directory, harnesses[index].Javac).Output);
    Assert.That(outputs, Is.EqualTo(Enumerable.Range(0, 8).Select(index => string.Concat(Enumerable.Repeat(index.ToString(CultureInfo.InvariantCulture), 200)))));
  }

  /// <summary>Compiled classes run without a compile, with the arguments of <c>main</c> as given, none and empty ones among them (#3692).</summary>
  [TestCase(new string[0], "0:")]
  [TestCase(new[] { "calls.txt" }, "1:calls.txt|")]
  [TestCase(new[] { "a b", "", "Grüße" }, "3:a b||Grüße|")]
  public void Execute_RunsCompiledClassesWithTheirArguments(string[] arguments, string output) {
    var (directory, javac) = this.Harness("System.out.print(args.length + \":\"); for (String a : args) System.out.print(a + \"|\");");
    using var worker = JvmWorker.Start();
    Assert.That(worker.Request(null, "", ["-d", directory, .. javac]), Is.EqualTo(new JvmRun(0, "", "")));
    Assert.That(worker.Execute("Harness", directory, arguments), Is.EqualTo(new JvmRun(0, output, "")));
    Assert.That(JvmWorker.ExecuteOn(JvmWorker.FindTool("java"), JvmWorker.DefaultOptions, "Harness", directory, arguments), Is.EqualTo(new JvmRun(0, output, "")));
  }

  /// <summary>A run without a compile finds only the classes on its class path, and one that throws is exit code 1 with the trace.</summary>
  [Test]
  public void Execute_FailsLikeAJavaOfItsOwn() {
    var (directory, javac) = this.Harness("throw new IllegalStateException(\"from main\");");
    using var worker = JvmWorker.Start();
    worker.Request(null, "", ["-d", directory, .. javac]);
    var thrown = worker.Execute("Harness", directory, []);
    Assert.That((thrown.ExitCode, thrown.Output), Is.EqualTo((1, "")));
    Assert.That(thrown.Errors, Does.StartWith("java.lang.IllegalStateException: from main"));
    Assert.That(worker.Execute("Missing", directory, []).Errors, Does.StartWith("java.lang.ClassNotFoundException: Missing"));
    Assert.That(worker.IsAlive, Is.True);
  }

  /// <summary>A compile has arguments: none would have <c>javac</c> print its usage, so the request is refused before it is sent.</summary>
  [Test]
  public void ARequestWithoutTheArgumentsOfJavac_IsRefused() {
    using var worker = JvmWorker.Start();
    Assert.That(() => worker.Request("Harness", ""), Throws.ArgumentException.With.Property(nameof(ArgumentException.ParamName)).EqualTo("javac"));
    Assert.That(worker.IsAlive, Is.True);
  }

  /// <summary>
  /// The options of the start hold for every request and keep the pools apart: a recursion that the
  /// default stack of a thread cannot hold ends in <c>-Xss64m</c>, in a worker of its own options only.
  /// </summary>
  [Test]
  public void TheOptionsOfTheStart_HoldForEveryRequest() {
    var (directory, javac) = this.Harness("System.out.print(depth(200000));", "static int depth(int n) { return n == 0 ? 0 : 1 + depth(n - 1); }");
    var java = JvmWorker.FindTool("java");
    string[] large = ["-XX:-UsePerfData", "-Xss64m"];
    var small = JvmWorker.RunOn(java, "Harness", directory, javac);
    Assert.That(small.ExitCode, Is.EqualTo(1));
    Assert.That(small.Errors, Does.StartWith("java.lang.StackOverflowError"));
    Assert.That(JvmWorker.ExecuteOn(java, large, "Harness", directory, []), Is.EqualTo(new JvmRun(0, "200000", "")));
    Assert.That(JvmWorker.ExecuteOn(java, JvmWorker.DefaultOptions, "Harness", directory, []).Errors, Does.StartWith("java.lang.StackOverflowError"));

    using var worker = JvmWorker.Start(java, options: large);
    Assert.That(worker.Execute("Harness", directory, []), Is.EqualTo(new JvmRun(0, "200000", "")));
  }

}
