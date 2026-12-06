using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The host process in the IR (#1739, ADR 0010): the arguments, the two streams, the exit status, the
/// environment and the platform, run by the interpreter against a fixed host, checked by the verifier,
/// kept by the module format, and written or refused by each backend by its capability table.
/// </summary>
[TestFixture]
public sealed class HostProcessTests {

  /// <summary>A variable no environment the tests run in sets.</summary>
  internal const string Unset = "POLYPILER_HOST_UNSET_VARIABLE";

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrStrConst S(string text) => new(text);

  private static IrExprStmt Out(IrExpr text) => new(IrHost.Of(IrHostOp.WriteOutput, text));

  private static IrExprStmt Err(IrExpr text) => new(IrHost.Of(IrHostOp.WriteError, text));

  private static IrModule Run(params IrStmt[] body) => Run([], body);

  private static IrModule Run(IrLocal[] locals, params IrStmt[] body)
    => new("HostProcess", [new IrFunction("Run", true, IrType.Void, [], locals, new IrBlock([.. body, new IrReturn(null)]))]);

  /// <summary>
  /// The module of the scenario: the first two arguments joined by <c>|</c>, a warning on standard
  /// error, <c>HOME</c> and an unset variable (written <c>&lt;unset&gt;</c>), the platform, and the exit
  /// status of the number of arguments.
  /// </summary>
  internal static IrModule Process() {
    var arguments = new IrLocal("arguments", IrHostOperations.TypeOf(IrHostOp.Arguments));
    var value = new IrLocal("value", IrType.String);
    IrExpr Argument(int index) => new IrCollection(IrCollectionOp.ListGet, IrType.String, [new IrLocalRef(arguments), I(index)]);
    IEnumerable<IrStmt> Variable(string name) => [
      new IrAssign(value, IrHost.Of(IrHostOp.Environment, S(name))),
      Out(new IrConditional(new IrIsNull(new IrLocalRef(value)), S("<unset>"), new IrLocalRef(value))),
      Out(S("\n"))
    ];
    return Run([arguments, value], [
      new IrDeclare(arguments, IrHost.Of(IrHostOp.Arguments)),
      new IrDeclare(value, null),
      Out(Argument(0)), Out(S("|")), Out(Argument(1)), Out(S("\n")),
      Err(S("warning\n")),
      .. Variable("HOME"),
      .. Variable(Unset),
      Out(IrHost.Of(IrHostOp.Platform)), Out(S("\n")),
      new IrExprStmt(IrHost.Of(IrHostOp.Exit, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(arguments)])))
    ]);
  }

  /// <summary>Runs <c>Run</c> of a module against a fixed host: what it wrote to each stream and its exit status, or <see langword="null"/> when it returned.</summary>
  internal static (string Output, string Error, int? Status) Interpret(IrModule module, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, string platform = "linux") {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var host = new FixedHost(arguments, environment, platform);
    int? status = null;
    try {
      IrInterpreter.InstantiateHosted(module, host).Call("Run", []);
    } catch (IrExitException exit) {
      status = exit.Status;
    }

    return (host.Output, host.Error, status);
  }

  private static readonly Dictionary<string, string> _home = new() { ["HOME"] = "/home/x" };

  [Test]
  public void TheScenario_RunsAgainstAFixedHost()
    => Assert.That(Interpret(Process(), ["a", "bb"], _home), Is.EqualTo(("a|bb\n/home/x\n<unset>\nlinux\n", "warning\n", (int?)2)));

  [Test]
  public void Arguments_AreKeptWholeAndCounted() {
    var (output, _, status) = Interpret(Process(), ["a b", "éß", "third"], _home);
    Assert.That((output.Split('\n')[0], status), Is.EqualTo(("a b|éß", (int?)3)));
  }

  [Test]
  public void NoArguments_AreAnEmptyList() {
    var count = Run(new IrExprStmt(IrHost.Of(IrHostOp.Exit, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [IrHost.Of(IrHostOp.Arguments)]))));
    Assert.That(Interpret(count, [], _home).Status, Is.Zero);
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(255)]
  public void TheExitStatus_IsTheOperand(int status)
    => Assert.That(Interpret(Run(new IrExprStmt(IrHost.Of(IrHostOp.Exit, I(status))), Out(S("after"))), [], _home), Is.EqualTo(("", "", (int?)status)));

  [Test]
  public void AModuleThatReturns_HasNoStatus()
    => Assert.That(Interpret(Run(Out(S("done"))), [], _home), Is.EqualTo(("done", "", (int?)null)));

  [TestCase("set", "set")]
  [TestCase("", "")]
  public void AVariableThatIsSet_IsItsValue(string value, string expected)
    => Assert.That(Interpret(Run(Out(IrHost.Of(IrHostOp.Environment, S("V")))), [], new Dictionary<string, string> { ["V"] = value }).Output, Is.EqualTo(expected));

  [Test]
  public void AVariableOfANullName_IsNotSet()
    => Assert.That(Interpret(Run(Out(new IrConditional(new IrIsNull(IrHost.Of(IrHostOp.Environment, new IrNull(IrType.String))), S("none"), S("some")))), [], _home).Output, Is.EqualTo("none"));

  [Test]
  public void TheStreams_EachKeepTheirTextInOrder() {
    var module = Run(Out(S("1")), Err(S("a")), Out(S("2")), Err(S("b")), Out(new IrNull(IrType.String)), Err(new IrNull(IrType.String)));
    Assert.That(Interpret(module, [], _home), Is.EqualTo(("12", "ab", (int?)null)));
  }

  [Test]
  public void AWrittenLine_GoesToTheHostsOutputWithAFeed()
    => Assert.That(Interpret(Run(Out(S("a")), new IrWriteLine(S("b")), Out(S("c"))), [], _home).Output, Is.EqualTo("ab\nc"));

  [TestCase("linux")]
  [TestCase("windows")]
  [TestCase("darwin")]
  [TestCase("other")]
  public void ThePlatform_IsTheHosts(string platform)
    => Assert.That(Interpret(Run(Out(IrHost.Of(IrHostOp.Platform))), [], _home, platform).Output, Is.EqualTo(platform));

  [Test]
  public void TheExit_RunsNoFinallyBlockAndNoCatchStopsIt() {
    var module = Run(
      new IrTry(new IrBlock([new IrExprStmt(IrHost.Of(IrHostOp.Exit, I(3)))]),
        [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([Out(S("caught"))]))],
        new IrBlock([Out(S("finally"))])));
    Assert.That(Interpret(module, [], _home), Is.EqualTo(("", "", (int?)3)));
  }

  [Test]
  public void WithoutAHost_AHostOperationFailsWithTheStableMessage() {
    var module = new IrModule("HostProcess", [new IrFunction("Count", true, IrType.I32, [], [],
      new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [IrHost.Of(IrHostOp.Arguments)]))]))]);
    Assert.That(() => IrInterpreter.Call(module, "Count", []), Throws.InvalidOperationException.With.Message.EqualTo(IrInterpreter.NoHost));
  }

  [Test]
  public void TheExitStatus_IsInTheMessage() => Assert.That(new IrExitException(4).Message, Is.EqualTo("The program exited with the status 4."));

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  [Test]
  public void TheVerifier_RefusesAWriteOfAnInt()
    => Assert.That(Problems(Run(new IrExprStmt(new IrHost(IrHostOp.WriteOutput, IrType.Void, [I(1)])))), Has.Some.Contains("HostWrite of a i32, expected a str"));

  [Test]
  public void TheVerifier_RefusesAnExitOfAString()
    => Assert.That(Problems(Run(new IrExprStmt(new IrHost(IrHostOp.Exit, IrType.Void, [S("1")])))), Has.Some.Contains("HostExit of a str, expected a i32"));

  [Test]
  public void TheVerifier_RefusesAnEnvironmentOfAnInt()
    => Assert.That(Problems(Run(Out(new IrHost(IrHostOp.Environment, IrType.String, [I(1)])))), Has.Some.Contains("HostEnvironment of a i32, expected a str"));

  [Test]
  public void TheVerifier_RefusesAMissingOperand()
    => Assert.That(Problems(Run(new IrExprStmt(new IrHost(IrHostOp.Exit, IrType.Void, [])))), Has.Some.Contains("HostExit takes 1 operands, not 0"));

  [Test]
  public void TheVerifier_RefusesAWrongType()
    => Assert.That(Problems(Run(Out(new IrHost(IrHostOp.Platform, IrType.Void, [])))), Has.Some.Contains("HostPlatform has the type void, expected str"));

  [Test]
  public void TheModuleFormat_KeepsEveryOperation() {
    var module = Process();
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(Interpret(read, ["a", "bb"], _home), Is.EqualTo(Interpret(module, ["a", "bb"], _home)));
    Assert.That(IrTree.Nodes(read.Functions[0].Body).OfType<IrHost>().Select(operation => operation.Op),
      Is.EqualTo(IrTree.Nodes(module.Functions[0].Body).OfType<IrHost>().Select(operation => operation.Op)));
  }

  [Test]
  public void ATreeRebuilt_KeepsTheOperation() {
    var rebuilt = (IrHost)IrTree.With(IrHost.Of(IrHostOp.Environment, S("A")), [S("B")]);
    Assert.That((rebuilt.Op, rebuilt.Type, rebuilt.Arguments.Single()), Is.EqualTo((IrHostOp.Environment, IrType.String, (IrExpr)S("B"))));
  }

  [Test]
  public void AFunctionRenamed_KeepsItsHostOperations() {
    var renamed = IrGenerics.Rename(Process(), new Dictionary<string, string> { ["Run"] = "Main" });
    Assert.That(Interpret(IrGenerics.Rename(renamed, new Dictionary<string, string> { ["Main"] = "Run" }), ["a", "bb"], _home), Is.EqualTo(Interpret(Process(), ["a", "bb"], _home)));
  }

  [Test]
  public void TheLibraryLegalization_KeepsTheHostOperations() {
    var legalized = Polypiler.Core.Legalize.LibraryLegalization.Lower(Process(), () => Polypiler.Tests.Helpers.Support.HelperHarness.Library, Polypiler.Core.Legalize.TrapLibrary.Call);
    Assert.That(Interpret(legalized, ["a", "bb"], _home), Is.EqualTo(Interpret(Process(), ["a", "bb"], _home)));
  }

  [Test]
  public void TheInitializerOfAModule_RunsAgainstTheHost() {
    var start = new IrFunction("Start", false, IrType.Void, [], [], new IrBlock([Out(S("loaded")), new IrReturn(null)]));
    var module = Run(Out(S("+run"))) is var plain ? plain with { Functions = [.. plain.Functions, start], Initializer = "Start" } : null!;
    Assert.That(Interpret(module, [], _home).Output, Is.EqualTo("loaded+run"));
  }

  [Test]
  public void ThePlatforms_AreTheFourNames() => Assert.That(IrHostOperations.Platforms, Is.EqualTo(new[] { "linux", "windows", "darwin", "other" }));

  [TestCase(IrHostOp.WriteOutput, "HostWrite")]
  [TestCase(IrHostOp.WriteError, "HostWrite")]
  [TestCase(IrHostOp.Arguments, "HostArguments")]
  public void AnOperation_IsNamedAsTheADRNamesIt(IrHostOp op, string name) => Assert.That(IrHostOperations.Name(op), Is.EqualTo(name));

  // The backends.

  [Test]
  public void CSharp_WritesTheProcessOfDotNet() {
    var text = CSharpEmitter.Emit(Process(), CSharpProfile.Net100).Single().Content;
    Assert.That(text, Does.Contain("global::System.Environment.GetCommandLineArgs()").And.Contain("HostStreams.Err(\"warning\\u000A\")").And.Contain("new global::System.Text.UTF8Encoding(false)")
      .And.Contain("global::System.Environment.Exit(").And.Contain("global::System.Environment.GetEnvironmentVariable(\"HOME\")")
      .And.Contain("RuntimeInformation.IsOSPlatform"));
  }

  [Test]
  public void CSharp_NamesThePlatformByOSVersionBeforeDotNetStandard()
    => Assert.That(CSharpEmitter.Emit(Process(), CSharpProfile.Net48).Single().Content, Does.Contain("OSVersion.Platform").And.Not.Contain("RuntimeInformation"));

  [Test]
  public void CSharp_WithoutTheRow_RefusesEachOperationOnce() {
    var table = new CSharpCapabilities(CSharpCapabilities.Default.Rows.Where(row => row.Name != CSharpHostRows.Process));
    Assert.That(CSharpEmitter.Check(Process(), CSharpProfile.Net100, table).Select(problem => problem.Message), Is.EquivalentTo(new[] {
      "host operation 'HostArguments' cannot be expressed in profile 'net10.0': it has no process",
      "host operation 'HostWrite' cannot be expressed in profile 'net10.0': it has no process",
      "host operation 'HostEnvironment' cannot be expressed in profile 'net10.0': it has no process",
      "host operation 'HostPlatform' cannot be expressed in profile 'net10.0': it has no process",
      "host operation 'HostExit' cannot be expressed in profile 'net10.0': it has no process"
    }));
  }

  [Test]
  public void CSharp_EveryProfileHasTheProcess() {
    foreach (var profile in CSharpProfile.All)
      Assert.That(CSharpEmitter.Check(Process(), profile), Is.Empty, profile.Name);
  }

  private static IEnumerable<CSharpProfile> CSharpProfiles => CSharpProfile.All;

  /// <summary>The process, its standard streams in UTF-8 through <c>HostStreams</c> among it, is what the compiler of each profile accepts.</summary>
  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_EveryProfile_WritesTheProcessItsCompilerAccepts(CSharpProfile profile) {
    var text = CSharpEmitter.Emit(Process(), profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  [Test]
  public void JavaScript_OnNode_WritesTheProcess() {
    var text = JavaScriptEmitter.Emit(Process(), JavaScriptProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("process.argv.slice(2)").And.Contain("process.stderr").And.Contain("process.exit(")
      .And.Contain("process.env[name]").And.Contain("process.platform"));
  }

  [TestCase("es2022", "iife", null)]
  [TestCase("es5", "cjs", JavaScriptHost.Browser)]
  [TestCase("es2022", "esm", JavaScriptHost.Browser)]
  public void JavaScript_InABrowser_RefusesEachOperationOnce(string level, string module, JavaScriptHost? host) {
    var profile = JavaScriptProfile.Parse(level, module, module == "iife" ? "Lib" : null);
    if (host is { } given)
      profile = profile with { Host = given };

    Assert.That(JavaScriptEmitter.Check(Process(), profile).Select(problem => problem.Message), Is.EquivalentTo(new[] {
      $"host operation 'HostArguments' cannot be expressed in profile '{level}': it has no process",
      $"host operation 'HostWrite' cannot be expressed in profile '{level}': it has no process",
      $"host operation 'HostEnvironment' cannot be expressed in profile '{level}': it has no process",
      $"host operation 'HostPlatform' cannot be expressed in profile '{level}': it has no process",
      $"host operation 'HostExit' cannot be expressed in profile '{level}': it has no process"
    }));
  }

  [Test]
  public void JavaScript_AScriptOnNode_HasTheProcess()
    => Assert.That(JavaScriptEmitter.Check(Process(), JavaScriptProfile.Parse("es2022", "iife", "Lib") with { Host = JavaScriptHost.Node }), Is.Empty);

  [Test]
  public void JavaScript_TheHostDefaults_FollowTheModuleFormat() {
    Assert.That(JavaScriptProfile.Parse("es2022", "esm").Host, Is.EqualTo(JavaScriptHost.Node));
    Assert.That(JavaScriptProfile.Parse("es5", "cjs").Host, Is.EqualTo(JavaScriptHost.Node));
    Assert.That(JavaScriptProfile.Parse("es2022", "iife", "Lib").Host, Is.EqualTo(JavaScriptHost.Browser));
  }

  [Test]
  public void JavaScript_AHostOtherThanTheDefault_IsStated() {
    Assert.That((JavaScriptProfile.Parse("es2022", "esm") with { Host = JavaScriptHost.Browser }).ToString(), Is.EqualTo("es2022, esm, browser host"));
    Assert.That((JavaScriptProfile.Parse("es2022", "iife", "Lib") with { Host = JavaScriptHost.Node }).ToString(), Is.EqualTo("es2022, iife as the global Lib, node host"));
    Assert.That((JavaScriptProfile.Parse("es2022", "esm") with { Host = JavaScriptHost.Node }).ToString(), Is.EqualTo("es2022, esm"));
  }

  [TestCase("node", JavaScriptHost.Node)]
  [TestCase("browser", JavaScriptHost.Browser)]
  [TestCase("deno", null)]
  public void JavaScript_AHostIsNamed(string name, JavaScriptHost? host) => Assert.That(JavaScriptProfile.HostNamed(name), Is.EqualTo(host));

  [Test]
  public void Python_HasNoProcessYet() => Assert.That(PythonEmitter.Check(Process(), PythonProfile.Default), Is.Not.Empty);

  [Test]
  public void Rust_HasNoProcessYet() => Assert.That(RustEmitter.Check(Process(), RustProfile.Default), Is.Not.Empty);

}
