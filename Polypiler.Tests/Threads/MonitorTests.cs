using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Effects;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Threads;

/// <summary>
/// The monitor and the volatile mark of the IR (#2362), from Kotlin's <c>@Synchronized</c> and <c>@Volatile</c>: the verifier,
/// the interpreter on its one thread, the binary module format, the C# backend's <c>lock</c> and <c>volatile</c> in the oldest
/// and the newest profile, and the rewrite for a target without threads. The expected values are kotlinc's.
/// </summary>
[TestFixture]
public sealed class MonitorTests {

  private const string Source = """
    class Box {
      var n = 0
      @Volatile var flag = false
      @Volatile var total = 0L
      @Synchronized fun add(k: Int): Int { n += k; total += k.toLong(); return n }
      @Synchronized fun twice(k: Int): Int = add(k) + add(k)
      @Synchronized fun empty() { }
      @Synchronized fun boom(k: Int): Int { if (k > 0) throw IllegalStateException("boom"); return k }
    }
    @Volatile var count = 0L
    fun f(a: Int): Int { val b = Box(); b.flag = true; count += 1L; return b.add(a) + b.twice(1) + (if (b.flag) 100 else 0) + b.total.toInt() }
    fun g(a: Int): Int { val b = Box(); try { b.boom(a) } catch (e: IllegalStateException) { return -1 }; b.empty(); return b.add(a) }
    """;

  private static IrModule _module = null!;

  [OneTimeSetUp]
  public static void Import() {
    var result = KotlinFrontend.Import("Threads.kt", Source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    _module = result.Module!;
    Assert.That(IrVerifier.Verify(_module), Is.Empty);
  }

  private static IrClassType BoxType => _module.Types.OfType<IrClassType>().Single(type => type.Name == "Box");

  private static IrModule With(IrModule module, params IrStmt[] body)
    => module with { Functions = [.. module.Functions, new IrFunction("H", true, IrType.I32, [], [], new IrBlock(body))] };

  /// <summary>
  /// Test design 1, 3 and 4: the members hold a monitor on this; a synchronized member calling another on the same object
  /// enters it again; a throw leaves it. f(2) = 2 + (3 + 4) + 100 + 4; g(0) = 0 after empty(), g(1) = -1.
  /// </summary>
  [TestCase("f", 2, 113)]
  [TestCase("g", 0, 0)]
  [TestCase("g", 1, -1)]
  public void SynchronizedMembers_RunAsKotlinRunsThem(string function, int argument, int expected) {
    Assert.That(IrThreads.Monitors(_module), Is.EqualTo(4));
    Assert.That(IrInterpreter.Call(_module, function, [argument]), Is.EqualTo(expected));
  }

  /// <summary>Test design, error path: kotlinc refuses @Volatile on a val, a property of a class or of the file; so does the frontend.</summary>
  [TestCase("class C { @Volatile val x = 0 }\nfun f(a: Int): Int = a", "x")]
  [TestCase("class C(@Volatile val x: Int)\nfun f(a: Int): Int = C(a).x", "x")]
  [TestCase("@Volatile val y = 1L\nfun f(a: Int): Int = a", "y")]
  public void AVolatileVal_IsRefused(string source, string name) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.EqualTo((KotlinFrontend.TypeCode, $"the val '{name}' is @Volatile, which only a var may be")));
  }

  /// <summary>Test design 2: a synchronized function without an instance - of the file, of an object - keeps the warning that its lock is dropped and holds no monitor.</summary>
  [TestCase("@Synchronized fun f(a: Int): Int = a")]
  [TestCase("object O { @Synchronized fun g(a: Int): Int = a }\nfun f(a: Int): Int = O.g(a)")]
  public void ASynchronizedFunctionWithoutAnInstance_KeepsTheWarning(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { KotlinFrontend.DroppedGuaranteeCode }));
    Assert.That(IrThreads.Monitors(result.Module!), Is.Zero);
  }

  /// <summary>Test design 4: a monitor on null traps before its body, as C# and the JVM throw.</summary>
  [Test]
  public void AMonitorOnNull_Traps() {
    var module = With(_module, new IrMonitor(new IrNull(IrType.Object(BoxType)), new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))])), new IrReturn(new IrConst(IrType.I32, 0)));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(() => IrInterpreter.Call(module, "H", []), Throws.InstanceOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.NullReference));
  }

  /// <summary>Test design, error path: the verifier refuses a monitor on a value that is no object, and checks its body.</summary>
  [Test]
  public void TheVerifier_RefusesAMonitorOnANumber_AndChecksTheBody() {
    var onNumber = With(_module, new IrMonitor(new IrConst(IrType.I32, 1), new IrBlock([])), new IrReturn(new IrConst(IrType.I32, 0)));
    Assert.That(IrVerifier.Verify(onNumber).Select(diagnostic => diagnostic.Message), Has.Some.Contains("the target of a monitor is i32"));
    var badBody = With(_module, new IrMonitor(new IrNull(IrType.Object(BoxType)), new IrBlock([new IrReturn(null)])), new IrReturn(new IrConst(IrType.I32, 0)));
    Assert.That(IrVerifier.Verify(badBody), Is.Not.Empty);
  }

  /// <summary>The binary module format keeps the monitors and the volatile marks, and a plain field and global stay plain.</summary>
  [Test]
  public void TheModuleFormat_KeepsTheMonitorsAndTheVolatileMarks() {
    var read = IrModuleFormat.Read(IrModuleFormat.Write(_module));
    Assert.Multiple(() => {
      Assert.That(IrThreads.Monitors(read), Is.EqualTo(4));
      Assert.That(read.Globals.Single(global => global.Name == "count").IsVolatile, Is.True);
      var fields = read.Types.OfType<IrClassType>().Single(type => type.Name == "Box").Fields;
      Assert.That(fields.Select(field => (field.Name, field.IsVolatile)), Is.EqualTo(new[] { ("n", false), ("flag", true), ("total", true) }));
      Assert.That(IrThreads.VolatileMarks(read), Is.EqualTo(3));
      Assert.That(IrInterpreter.Call(read, "f", [2]), Is.EqualTo(113));
    });
  }

  /// <summary>Test design, error path: a visibility beside the volatile bit that names no visibility is a damaged module.</summary>
  [Test]
  public void TheModuleFormat_RefusesAnUnknownVisibilityBesideTheVolatileBit() {
    var bytes = IrModuleFormat.Write(_module);
    // The field 'flag' is its name, its type, read-only (false) and the visibility with the volatile bit (0x40); 0x4F is none.
    var name = System.Text.Encoding.UTF8.GetBytes("\u0004flag");
    var at = bytes.AsSpan().IndexOf(name);
    var flags = Array.IndexOf(bytes, (byte)0x40, at + name.Length);
    bytes[flags] = 0x4F;
    Assert.That(() => IrModuleFormat.Read(bytes), Throws.InstanceOf<InvalidDataException>());
  }

  /// <summary>
  /// A target without threads: every monitor becomes the evaluation of its target and its body, which computes the same; a
  /// module without one is returned as it is.
  /// </summary>
  [Test]
  public void Unlocked_WritesEveryMonitorAsItsBody() {
    var unlocked = IrThreads.Unlocked(_module);
    Assert.Multiple(() => {
      Assert.That(IrThreads.Monitors(unlocked), Is.Zero);
      Assert.That(IrVerifier.Verify(unlocked), Is.Empty);
      Assert.That(IrInterpreter.Call(unlocked, "f", [2]), Is.EqualTo(113));
      Assert.That(IrInterpreter.Call(unlocked, "g", [1]), Is.EqualTo(-1));
      Assert.That(IrThreads.Unlocked(unlocked), Is.SameAs(unlocked));
    });
  }

  /// <summary>
  /// A load and a store of a volatile field or global is a volatile access (ADR 0012): a read and a write of its place, marked
  /// volatile, in the effect summary and in the accesses; those of a plain one are not.
  /// </summary>
  [TestCase("count", IrPlaceKind.Global, true)]
  [TestCase("plain", IrPlaceKind.Global, false)]
  [TestCase("total", IrPlaceKind.Field, true)]
  [TestCase("n", IrPlaceKind.Field, false)]
  public void AnAccessOfAVolatilePlace_IsAVolatileAccess(string name, IrPlaceKind kind, bool isVolatile) {
    var place = new IrPlace(kind, name);
    var one = new IrConst(IrType.I32, 1);
    IrStmt load, store;
    if (kind == IrPlaceKind.Global) {
      var global = new IrGlobal(name, IrType.I32, null) { IsVolatile = isVolatile };
      (load, store) = (new IrExprStmt(new IrGlobalRef(global)), new IrGlobalAssign(global, one));
    } else {
      var field = BoxType.Fields.Single(field => field.Name == name);
      var target = new IrNull(IrType.Object(BoxType));
      (load, store) = (new IrExprStmt(new IrFieldLoad(target, field)), new IrFieldStore(target, field, new IrConst(field.Type, 1)));
    }

    foreach (var (statement, isStore) in new[] { (load, false), (store, true) }) {
      var function = new IrFunction("H", true, IrType.Void, [], [], new IrBlock([statement]));
      var effects = IrEffectQuery.Of(_module with { Functions = [function] }, "H");
      Assert.Multiple(() => {
        Assert.That(effects.Volatile, isVolatile ? Is.EquivalentTo(new[] { place }) : Is.Empty);
        Assert.That(effects.Reads.Contains(place), Is.EqualTo(isVolatile || !isStore));
        Assert.That(effects.Writes.Contains(place), Is.EqualTo(isVolatile || isStore));
      });
      var access = new IrAccessQuery(_module with { Functions = [function] }, function).Of(statement, new ProgramPoint(function.Body, 0)).Single(access => access.Target == place);
      Assert.That((access.Volatile, access.Mode), Is.EqualTo((isVolatile, isVolatile ? IrAccessMode.ReadWrite : isStore ? IrAccessMode.Write : IrAccessMode.Read)));
    }
  }

  private static IEnumerable<TestCaseData> Profiles() => [
    new TestCaseData(CSharpProfile.Net20, "global::System.Threading.Thread.VolatileRead(ref").SetArgDisplayNames("net2.0"),
    new TestCaseData(CSharpProfile.Net100, "global::System.Threading.Volatile.Read(ref").SetArgDisplayNames("net10.0")
  ];

  /// <summary>
  /// Test design 1: C# writes each monitor as lock (this) and the volatile fields as volatile where C# takes the modifier, a
  /// long through Volatile (Thread.VolatileRead before .NET Framework 4.5), each a field of its own behind its property; it
  /// builds without complaint and computes as kotlinc.
  /// </summary>
  [TestCaseSource(nameof(Profiles))]
  public void CSharp_WritesLockAndVolatile_AndComputesAsKotlin(CSharpProfile profile, string longRead) {
    var text = LegalizedCSharp.Emit(_module, profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
    Assert.Multiple(() => {
      Assert.That(text.Split("lock (this)").Length - 1, Is.EqualTo(4), text);
      Assert.That(text, Does.Contain("private volatile bool _flag;"));
      Assert.That(text, Does.Not.Contain("volatile long"));
      Assert.That(text, Does.Contain(longRead));
      Assert.That(text, Does.Not.Contain("MethodImpl"));
    });

    // The text of an older profile is checked against its reference assemblies above; it runs on .NET 10, where
    // Thread.VolatileRead is obsolete (SYSLIB0054), only as the newest profile writes it.
    if (profile != CSharpProfile.Net100)
      return;

    var compiled = GeneratedCSharp.Compile(text, checkOverflow: true);
    Assert.That(compiled.Outcome(new PrototypeCall("f", [2])), Is.EqualTo("113"));
    Assert.That(compiled.Outcome(new PrototypeCall("g", [1])), Is.EqualTo("-1"));
  }

  /// <summary>Test design 4: a throw out of a synchronized member of the C# leaves the monitor free; another thread takes it at once.</summary>
  [Test]
  public void CSharp_AThrowOutOfTheLock_LeavesTheMonitorFree() {
    var text = LegalizedCSharp.Emit(_module, CSharpProfile.Net100).Single().Content;
    var compiled = GeneratedCSharp.Compile(text, checkOverflow: true);
    var type = compiled.Type("Box");
    var box = Activator.CreateInstance(type)!;
    var boom = type.GetMethod("boom")!;
    Assert.That(() => boom.Invoke(box, [1]), Throws.InstanceOf<TargetInvocationException>());
    Assert.That(Monitor.IsEntered(box), Is.False);
    var taken = false;
    var other = new Thread(() => {
      taken = Monitor.TryEnter(box, 1000);
      if (taken)
        Monitor.Exit(box);
    });
    other.Start();
    other.Join();
    Assert.That(taken, Is.True);
  }

  /// <summary>
  /// A target without threads, through translate: the note single-threaded, the monitors gone and the volatile marks dropped,
  /// and the same value. C# keeps both and says nothing.
  /// </summary>
  [TestCase("javascript", true)]
  [TestCase("csharp", false)]
  public void Translate_NotesASingleThreadedTarget(string target, bool noted) {
    var directory = Directory.CreateTempSubdirectory("polypiler-2362-");
    try {
      var source = Path.Combine(directory.FullName, "Threads.kt");
      File.WriteAllText(source, Source);
      using var error = new StringWriter();
      var output = Path.Combine(directory.FullName, "out");
      var status = Program.Run(["translate", source, "--from", "kotlin", "--to", target, "--output", output], TextWriter.Null, error);
      Assert.That(status, Is.EqualTo((int)ExitCode.Success), error.ToString());
      Assert.That(error.ToString().Contains("note single-threaded: the target runs the code on one thread", StringComparison.Ordinal), Is.EqualTo(noted), error.ToString());
    } finally {
      directory.Delete(recursive: true);
    }
  }

}
