using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The members of <c>java.lang.System</c>, <c>exitProcess</c> and <c>synchronized</c> (#2920) on the host of
/// the IR. The outcomes on Linux are those of <c>kotlinc</c> 2.4.21 run with <c>POLY_X=x</c>; those on
/// Windows follow from the JVM's <c>os.name</c> and <c>line.separator</c> there.
/// </summary>
[TestFixture]
public sealed class KotlinJdkSystemTests {

  private const string Source = "import kotlin.system.exitProcess\nclass L\nfun f(a: Int): String {\n  var log = \"\"\n  val lock = L()\n  val v = synchronized(lock) { log += \"in\"; a * 2 }\n  synchronized(lock) { log += \"!\" }\n  val e = System.getenv(\"POLY_X\")\n  val m = System.getenv(\"POLY_MISSING\")\n  val win = System.getProperty(\"os.name\").startsWith(\"Windows\")\n  val lin = System.getProperty(\"os.name\").startsWith(\"Linux\")\n  val mac = System.getProperty(\"os.name\").startsWith(\"Mac\")\n  val any = System.getProperty(\"os.name\").startsWith(\"\")\n  return \"$log $v ${e ?: \"-\"} ${m ?: \"-\"} $win $lin $mac $any ${System.lineSeparator().length} ${System.getProperty(\"line.separator\").length}\"\n}\nfun g(a: Int): Int {\n  if (a > 0) exitProcess(a + 1)\n  return 7\n}";

  private static IrModule Module(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static object? Run(string source, string function, int a, string platform = "linux")
    => IrInterpreter.InstantiateHosted(Module(source), new FixedHost([], new Dictionary<string, string> { ["POLY_X"] = "x" }, platform)).Call(function, [a]);

  // The lock's block run once and its value; a variable set and one not; os.name and the line separator on each platform.
  [TestCase(3, "linux", "in! 6 x - false true false true 1 1")]
  [TestCase(0, "linux", "in! 0 x - false true false true 1 1")]
  [TestCase(3, "windows", "in! 6 x - true false false true 2 2")]
  [TestCase(3, "darwin", "in! 6 x - false false true true 1 1")]
  [TestCase(3, "other", "in! 6 x - false false false true 1 1")]
  public void TheMembers_AreTheJvms(int a, string platform, string expected)
    => Assert.That(Run(Source, "f", a, platform), Is.EqualTo(expected));

  /// <summary>exitProcess ends the process with its status where it runs, and not where it does not.</summary>
  [Test]
  public void ExitProcess_EndsWithItsStatus() {
    Assert.That(Run(Source, "g", 0), Is.EqualTo(7));
    Assert.That(() => Run(Source, "g", 2), Throws.TypeOf<IrExitException>().With.Property(nameof(IrExitException.Status)).EqualTo(3));
  }

  /// <summary>The clocks: the wall clock in whole milliseconds, the monotonic one never going back; the working directory.</summary>
  [Test]
  public void TheClocksAndTheWorkingDirectory_AreTheHosts() {
    const string Clocks = "fun f(a: Int): String {\n  val t = System.nanoTime()\n  val u = System.nanoTime()\n  return \"\" + System.currentTimeMillis() + \" \" + (u >= t) + \" \" + System.getProperty(\"user.dir\")\n}";
    var host = new FixedHost([], new Dictionary<string, string>());
    Assert.That(IrInterpreter.InstantiateHosted(Module(Clocks), host).Call("f", [0]), Is.EqualTo($"{host.WallClock / 1_000_000} true {host.WorkingDirectory}"));
  }

  // A property of the JVM; a prefix into the version of Windows; one known only when the program runs; exitProcess as a value.
  [TestCase("fun f(a: Int): String = System.getProperty(\"java.home\")", "System.getProperty of anything but")]
  [TestCase("fun f(a: Int): Boolean = System.getProperty(\"os.name\").startsWith(\"Windows 1\")", "the version of Windows")]
  [TestCase("fun f(a: Int, p: String): Boolean = System.getProperty(\"os.name\").startsWith(p)", "takes a constant here")]
  [TestCase("import kotlin.system.exitProcess\nfun f(a: Int): Int = if (a > 0) a else exitProcess(1)", "exitProcess as a value")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>
  /// A <c>val</c> of <c>System.getProperty("os.name")</c> read only by <c>startsWith</c> of a constant (#4085): what kotlinc
  /// 2.4.21 printed on openjdk 27 with <c>-Dos.name</c> set to <c>Linux</c>, <c>Windows 11</c>, <c>Mac OS X</c> and <c>FreeBSD</c>.
  /// </summary>
  private const string Held = "fun pick(a: Int): String {\n  val os = System.getProperty(\"os.name\")\n  return when {\n    os.startsWith(\"Windows\") -> \"w\"\n    os.startsWith(\"Linux\") -> \"l\"\n    os.startsWith(\"Mac\") -> \"m\"\n    else -> \"o\"\n  }\n}\nfun twice(a: Int): String {\n  val os = System.getProperty(\"os.name\")\n  return if (os.startsWith(\"Win\") || os.startsWith(\"Mac OS\")) \"desk\" else \"other\"\n}\nfun typed(a: Int): String {\n  val os: String? = System.getProperty(\"os.name\")\n  return if (os!!.startsWith(\"Linux\")) \"yes\" else \"no\"\n}\nfun typed2(a: Int): String {\n  val os: String = System.getProperty(\"os.name\")\n  return os.startsWith(\"\").toString() + a\n}";

  [TestCase("linux", "l other yes true1")]
  [TestCase("windows", "w desk no true1")]
  [TestCase("darwin", "m desk no true1")]
  [TestCase("other", "o other no true1")]
  public void AValOfTheOperatingSystemsName_ReadByStartsWith_IsTheJvms(string platform, string expected) {
    var module = Module(Held);
    var host = new FixedHost([], new Dictionary<string, string>(), platform);
    var instance = IrInterpreter.InstantiateHosted(module, host);
    Assert.That($"{instance.Call("pick", [0])} {instance.Call("twice", [0])} {instance.Call("typed", [0])} {instance.Call("typed2", [1])}", Is.EqualTo(expected));
  }

  /// <summary>Test design 6: the held name in C# on this machine, the host's platform as the JVM names it.</summary>
  [Test]
  public void InCSharp_AValOfTheOperatingSystemsName_IsTheJvms() {
    var text = LegalizedCSharp.Emit(Module(Held + "\nfun f(): String = pick(0)"), CSharpProfile.Default)[0].Content;
    var expected = OperatingSystem.IsWindows() ? "w" : OperatingSystem.IsMacOS() ? "m" : OperatingSystem.IsLinux() ? "l" : "o";
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(expected));
  }

  private const string HeldOs = "fun f(a: Int): String {\n  val os = System.getProperty(\"os.name\")\n";

  // Any other use of the held name, a var, and a prefix that is no constant: refused as the call itself is.
  [TestCase(HeldOs + "  return \"$os\"\n}", TestName = "{m}(template)")]
  [TestCase(HeldOs + "  return (os == \"Linux\").toString()\n}", TestName = "{m}(comparison)")]
  [TestCase("fun g(s: String) = s\n" + HeldOs + "  return g(os)\n}", TestName = "{m}(argument)")]
  [TestCase(HeldOs + "  return os\n}", TestName = "{m}(returned)")]
  [TestCase(HeldOs + "  return os.contains(\"n\").toString()\n}", TestName = "{m}(contains)")]
  [TestCase("fun f(a: Int): String {\n  var os = System.getProperty(\"os.name\")\n  return os.startsWith(\"L\").toString()\n}", TestName = "{m}(var)")]
  public void AnyOtherUseOfTheHeldName_IsRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("System.getProperty of anything but"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void APrefixOfTheHeldNameThatIsNoConstant_IsRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", HeldOs.Replace("f(a: Int)", "f(a: Int, p: String)", StringComparison.Ordinal) + "  return os.startsWith(p).toString()\n}");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("takes a constant here"));
  }

}
