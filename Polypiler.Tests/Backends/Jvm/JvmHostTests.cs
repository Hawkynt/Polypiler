using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The host operations of the process, the clock and random numbers on the JVM (#2937, ADR 0010), run by
/// <c>java -Xverify:all</c> against the operating system.
/// </summary>
[TestFixture]
public sealed class JvmHostTests {

  private static readonly IrLocal _text = L("text", IrType.String);
  private static readonly IrLocal _count = L("count", IrType.I32);
  private static readonly IrLocal _instant = L("instant", IrType.I64);

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  private static IrExprStmt Do(IrHostOp op, params IrExpr[] arguments) => new(IrHost.Of(op, arguments));

  private static IrFunction Returning(string name, IrHostOp op, IrLocal[] parameters, params IrExpr[] arguments)
    => Function(name, IrHostOperations.TypeOf(op), parameters, new IrReturn(IrHost.Of(op, arguments)));

  private static IrModule Module() => new("Hosts", [
    Function("Out", IrType.Void, [_text], Do(IrHostOp.WriteOutput, R(_text))),
    Function("Err", IrType.Void, [_text], Do(IrHostOp.WriteError, R(_text))),
    Returning("Variable", IrHostOp.Environment, [_text], R(_text)),
    Returning("Path", IrHostOp.Environment, [], new IrStrConst("PATH")),
    Returning("Platform", IrHostOp.Platform, []),
    Returning("Draw", IrHostOp.Random, []),
    Returning("Secure", IrHostOp.SecureRandomBytes, [_count], R(_count)),
    Returning("Wall", IrHostOp.WallClock, []),
    Returning("Mono", IrHostOp.MonotonicClock, []),
    Returning("Offset", IrHostOp.LocalOffset, [_instant], R(_instant)),
    Function("Pause", IrType.Void, [_instant], Do(IrHostOp.Sleep, R(_instant)))
  ]);

  /// <summary>What a Java program prints whose <c>main</c> holds the statements given.</summary>
  private static string Run(JvmProfile profile, string body) {
    var module = Module();
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      import java.util.*;
      public class Harness {
        public static void main(String[] args) throws Exception {
      {{body}}
        }
      }
      """);
  }

  /// <summary>What a translated program with this <c>main</c> does.</summary>
  private static (int ExitCode, string Stdout, string Stderr) RunMain(JvmProfile profile, params IrStmt[] body) {
    var module = new IrModule("Program", [Function("main", IrType.Void, [], body)]);
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunJar(JvmEmitter.Emit(module, profile)[0]);
  }

  /// <summary>Test design 1, 2 and 14: constants, the empty text and null, without a line terminator.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Writes_ReachTheirStreamWithoutALineTerminator(JvmProfile profile) {
    var (status, output, error) = RunMain(profile,
      Do(IrHostOp.WriteOutput, new IrStrConst("out")), Do(IrHostOp.WriteOutput, new IrNull(IrType.String)), Do(IrHostOp.WriteOutput, new IrStrConst("")), Do(IrHostOp.WriteOutput, new IrStrConst("+")),
      Do(IrHostOp.WriteError, new IrStrConst("err")), Do(IrHostOp.WriteError, new IrNull(IrType.String)));
    Assert.That((status, output, error), Is.EqualTo((0, "out+", "err")));
  }

  /// <summary>
  /// Standard streams of a byte per character (#3977): the characters C3 and 89 are the two bytes the harness reads as one
  /// character of UTF-8, null writes nothing, and a character above 255 ends the program before it is written.
  /// </summary>
  [TestCaseSource(nameof(Profiles))]
  public void Writes_OfByteStreams_AreAByteForACharacter(JvmProfile profile) {
    var module = new IrModule("Program", [Function("main", IrType.Void, [],
      Do(IrHostOp.WriteOutput, new IrStrConst("\u00C3\u0089")), Do(IrHostOp.WriteOutput, new IrNull(IrType.String)),
      Do(IrHostOp.WriteError, new IrStrConst("\u00C3\u0089\n")), Do(IrHostOp.WriteOutput, new IrStrConst("A\u0100")))]) { StandardStreams = IrTextEncoding.Latin1 };
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var (status, output, error) = RunJar(JvmEmitter.Emit(module, profile)[0]);
    Assert.That((status, output), Is.EqualTo((1, "\u00C9")));
    Assert.That(error, Does.StartWith("\u00C9").And.Contain("IllegalArgumentException: codec can't encode a character above 255"));
  }

  /// <summary>Test design 1 and 2: a computed text; null writes nothing. Standard error is redirected to see it.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Writes_OfAComputedText_WriteNothingForNull(JvmProfile profile) => Assert.That(Run(profile, """
        java.io.ByteArrayOutputStream error = new java.io.ByteArrayOutputStream();
        System.setErr(new java.io.PrintStream(error, true));
        Hosts.Out("a"); Hosts.Out(null); Hosts.Out(""); Hosts.Out("b\n");
        Hosts.Err("c"); Hosts.Err(null); Hosts.Err("d");
        System.out.print(error);
    """), Is.EqualTo("ab\ncd"));

  /// <summary>Test design 3, 4 and 14: the process ends with the status, what was written is not lost, and no <c>finally</c> runs.</summary>
  [Test]
  public void Exit_EndsTheProcessWithItsStatus([ValueSource(nameof(ProfileNames))] string profile, [Values(0, 3, 255)] int status) {
    var ended = RunMain(JvmProfile.Parse(profile), new IrTry(
      Block(Do(IrHostOp.WriteOutput, new IrStrConst("before")), Do(IrHostOp.Exit, I(status)), Do(IrHostOp.WriteOutput, new IrStrConst("after"))),
      [], Block(Do(IrHostOp.WriteOutput, new IrStrConst("finally")))));
    Assert.That(ended, Is.EqualTo((status, "before", "")));
  }

  private static IEnumerable<string> ProfileNames() => JvmProfile.Names;

  /// <summary>Test design 5 and 14: the variable as the operating system gives it to this process, too.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Environment_IsTheVariableOrNull(JvmProfile profile) => Assert.That(Run(profile, """
        System.out.println(Hosts.Path().length() + " " + Hosts.Path().equals(Hosts.Variable("PATH")));
        System.out.println(Hosts.Variable("POLYPILER_NOT_SET") + " " + Hosts.Variable(null));
    """), Is.EqualTo($"{Environment.GetEnvironmentVariable("PATH")!.Length} true\nnull null"));

  /// <summary>Test design 6 and 14: the names Java gives the systems, and the system of this run.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Platform_IsOneOfTheFixedNames(JvmProfile profile) {
    var here = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "darwin" : "linux";
    Assert.That(Run(profile, """
          System.out.print(Hosts.Platform());
          for (String name : new String[] { "Linux", "Windows 11", "Mac OS X", "FreeBSD", "" }) {
            System.setProperty("os.name", name);
            System.out.print(" " + Hosts.Platform());
          }
      """), Is.EqualTo($"{here} linux windows darwin other other"));
  }

  /// <summary>Test design 7 and 14.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Random_DrawsFromTheHalfOpenUnitInterval(JvmProfile profile) => Assert.That(Run(profile, """
        Set<Double> draws = new HashSet<>();
        boolean inside = true;
        for (int i = 0; i < 1000; ++i) {
          double draw = Hosts.Draw();
          inside &= draw >= 0 && draw < 1;
          draws.add(draw);
        }
        System.out.println(inside + " " + (draws.size() > 990));
    """), Is.EqualTo("true true"));

  /// <summary>Test design 8 and 14: a negative count traps as a new array of that length does.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void SecureRandomBytes_AreAsManyAsAsked(JvmProfile profile) => Assert.That(Run(profile, """
        System.out.println(Hosts.Secure(0).length + " " + Hosts.Secure(1).length + " " + Hosts.Secure(64).length);
        System.out.println(Arrays.equals(Hosts.Secure(64), Hosts.Secure(64)));
        for (int count : new int[] { -1, Integer.MIN_VALUE })
          try {
            Hosts.Secure(count);
          } catch (ArithmeticException e) {
            System.out.println("trap");
          }
    """), Is.EqualTo("0 1 64\nfalse\ntrap\ntrap"));

  /// <summary>Test design 9, 10 and 14.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Clocks_CountNanoseconds(JvmProfile profile) => Assert.That(Run(profile, """
        long before = System.currentTimeMillis(), wall = Hosts.Wall(), after = System.currentTimeMillis();
        System.out.println(before * 1000000L <= wall && wall < (after + 1) * 1000000L);
        long first = Hosts.Mono();
        Thread.sleep(5);
        long elapsed = Hosts.Mono() - first;
        System.out.println(elapsed >= 4000000L && elapsed < 60000000000L);
    """), Is.EqualTo("true\ntrue"));

  /// <summary>
  /// Test design 11 and 14: the changes of Europe/Berlin in the tz database, a nanosecond before and at each; the one of
  /// 1949 lies before 1970, where cutting the nanoseconds off would give the instant of the change.
  /// </summary>
  [TestCaseSource(nameof(Profiles))]
  public void LocalOffset_IsThatOfTheInstant(JvmProfile profile) => Assert.That(Run(profile, """
        TimeZone.setDefault(TimeZone.getTimeZone("Europe/Berlin"));
        for (long change : new long[] { 1774746000L, 1792890000L, -639010800L })
          System.out.println(Hosts.Offset(change * 1000000000L - 1) + " " + Hosts.Offset(change * 1000000000L));
    """), Is.EqualTo("3600 7200\n7200 3600\n7200 3600"));

  /// <summary>Test design 12 and 14: never shorter than asked, a nanosecond over a millisecond included; none below 1.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Sleep_WaitsAtLeastAsLong(JvmProfile profile) => Assert.That(Run(profile, """
        for (long count : new long[] { Long.MIN_VALUE, -1, 0, 1, 20000000L, 20000001L }) {
          long start = System.nanoTime();
          Hosts.Pause(count);
          long elapsed = System.nanoTime() - start;
          System.out.print(elapsed >= count && elapsed < 10000000000L ? "+" : "-");
        }
    """), Is.EqualTo("++++++"));

  /// <summary>A lambda is a class of its own with its own constant pool; it calls the helpers of the module's class.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void ALambda_RunsTheOperationsToo(JvmProfile profile) {
    var signature = IrType.Function(IrType.Void, IrType.String);
    var written = L("written", IrType.String);
    var lambda = new IrLambda(signature, [], [written], [], Block(
      Do(IrHostOp.WriteOutput, R(written)), Do(IrHostOp.WriteOutput, IrHost.Of(IrHostOp.Environment, R(written))), Do(IrHostOp.Sleep, IrHost.Of(IrHostOp.LocalOffset, IrHost.Of(IrHostOp.WallClock))),
      Do(IrHostOp.SecureRandomBytes, I(1)), Do(IrHostOp.Platform), Do(IrHostOp.Random), Do(IrHostOp.MonotonicClock)));
    var ended = RunMain(profile, new IrExprStmt(new IrInvoke(IrType.Void, lambda, [new IrStrConst("POLYPILER_NOT_SET")])));
    Assert.That(ended, Is.EqualTo((0, "POLYPILER_NOT_SET", "")));
  }

  /// <summary>Test design 13: each operation without a form is refused by its name.</summary>
  [TestCase(IrHostOp.Arguments, "HostArguments")]
  [TestCase(IrHostOp.Program, "HostProgram")]
  [TestCase(IrHostOp.Exists, "HostExists")]
  [TestCase(IrHostOp.Remove, "HostRemove")]
  [TestCase(IrHostOp.MakeDirectory, "HostMakeDirectory")]
  [TestCase(IrHostOp.RemoveDirectory, "HostRemoveDirectory")]
  [TestCase(IrHostOp.List, "HostList")]
  [TestCase(IrHostOp.Size, "HostSize")]
  [TestCase(IrHostOp.IsDirectory, "HostIsDirectory")]
  [TestCase(IrHostOp.Modified, "HostModified")]
  [TestCase(IrHostOp.Rename, "HostRename")]
  [TestCase(IrHostOp.WorkingDirectory, "HostWorkingDirectory")]
  [TestCase(IrHostOp.LocalIsDst, "HostLocalIsDst")]
  [TestCase(IrHostOp.LocalAbbreviation, "HostLocalAbbreviation")]
  public void AnOperationWithoutAForm_IsRefusedByName(IrHostOp op, string name) {
    IrExpr[] arguments = [.. IrHostOperations.OperandsOf(op).Select(type => type == IrType.String ? (IrExpr)new IrStrConst("x") : I64(0))];
    var problems = JvmEmitter.Check(new IrModule("Refused", [Function("Run", IrType.Void, [], Do(op, arguments))]));
    Assert.That(problems.Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] { ("PLY3150", $"host operation '{name}' is not supported by the JVM backend") }));
  }

  /// <summary>Test design 13: the operations on an open file and on standard input.</summary>
  [Test]
  public void TheFiles_AreRefusedByName() {
    var file = L("file", IrHostFiles.TextFileType);
    var problems = JvmEmitter.Check(new IrModule("Refused", [Function("Run", IrType.Void, [],
      new IrDeclare(file, IrHost.Open(new IrStrConst("x"), IrFileOpen.Text(IrHostMode.Write, IrTextEncoding.Utf8, IrNewline.Lf))),
      Do(IrHostOp.WriteFile, R(file), new IrStrConst("y")), Do(IrHostOp.Close, R(file)), Do(IrHostOp.Read, IrHost.Of(IrHostOp.Input)))]));
    Assert.That(problems.Select(problem => problem.Message).Where(message => message.StartsWith("host", StringComparison.Ordinal)), Is.EqualTo(new[] { "Open", "Write", "Close", "Input", "Read" }
      .Select(name => $"host operation 'Host{name}' is not supported by the JVM backend")).AsCollection);
  }

  /// <summary>An operand without a form is refused, too.</summary>
  [Test]
  public void AnOperand_IsCheckedAsWell() {
    var problems = JvmEmitter.Check(new IrModule("Refused", [Function("Run", IrType.Void, [], Do(IrHostOp.WriteOutput, IrHost.Of(IrHostOp.Program)))]));
    Assert.That(problems.Select(problem => problem.Message), Is.EqualTo(new[] { "host operation 'HostProgram' is not supported by the JVM backend" }));
  }

}
