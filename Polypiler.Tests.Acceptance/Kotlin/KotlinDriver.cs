using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra.Ci;
using static Polypiler.Tests.Verification.Running.Support.RunnerTesting;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>A Kotlin file the driver calls: its text, its package and the IR module it was written from.</summary>
/// <param name="Source">The text of the file.</param>
/// <param name="Package">Its package.</param>
/// <param name="Module">The module as it was emitted, whose public functions the driver calls.</param>
/// <param name="Names">The Kotlin name of every function by its IR name.</param>
internal sealed record KotlinUnit(string Source, string Package, IrModule Module, IReadOnlyDictionary<string, string> Names) {

  /// <summary>The IR names of the functions the driver calls, or <see langword="null"/> for every public function of the module.</summary>
  public IReadOnlySet<string>? Only { get; init; }

}

/// <summary>
/// Compiles generated Kotlin with the pinned <c>kotlinc</c> and calls its functions on the pinned JDK,
/// through the cross-language runner and the sandbox of this host. Every unit gets a driver in its
/// package that reads one call per line - the function, then its arguments, an integer in decimal, a
/// floating-point number as the 64 bits of a double in hexadecimal, an array as its elements between
/// brackets - calls the function directly and prints one outcome per call in the notation of
/// <see cref="PrototypeFixture.Outcome"/>, so that an outcome compares with the C# compiler's and the
/// interpreter's as text. A trap is the JVM exception of the trap table of
/// <c>docs/reference/exceptions.md</c> ("Kotlin"), read back by its class and, for the
/// <c>ArithmeticException</c> the JVM throws itself, its message; any other exception ends the driver,
/// which fails the test. Many units compile in one run of the compiler, each in a folder named after
/// its package. A batch of calls runs in a <see cref="JvmWorker"/> that stays alive with the options a
/// <c>java</c> of its own would have, <c>-Xss64m</c> among them, and loads the jar afresh for each batch
/// (#3692): starting a JVM per batch cost a minute of the jvm layer. A batch that ends the JVM, by
/// <c>System.exit</c>, a crash or a kill, fails alone; the next batch gets a worker of its own.
/// </summary>
internal static class KotlinDriver {

  /// <summary>The source of the driver of a unit: its package, the helpers that read and show values, and one branch per public function.</summary>
  public static string Source(KotlinUnit unit) {
    var text = new StringBuilder();
    text.Append("package ").Append(unit.Package).Append("\n\n");
    text.Append(Support);
    text.Append("private fun call(p: List<String>): String = when (p[0]) {\n");
    foreach (var function in Polypiler.Kotlin.Testing.KotlinFixture.Callable(unit.Module).Where(function => unit.Only?.Contains(function.Name) ?? true)) {
      var name = unit.Names[function.Name];
      text.Append("    \"").Append(function.Name).Append("\" -> {\n");
      for (var index = 0; index < function.Parameters.Count; ++index)
        text.Append(CultureInfo.InvariantCulture, $"        val a{index} = {Parse(function.Parameters[index].Type, $"p[{index + 1}]")}\n");

      var arguments = string.Join(", ", Enumerable.Range(0, function.Parameters.Count).Select(index => "a" + index.ToString(CultureInfo.InvariantCulture)));
      var shown = new List<string>();
      if (function.ReturnType == IrType.Void) {
        text.Append("        ").Append(name).Append('(').Append(arguments).Append(")\n");
        shown.Add("\"void\"");
      } else {
        text.Append("        val r = ").Append(name).Append('(').Append(arguments).Append(")\n");
        shown.Add(Show(function.ReturnType, "r"));
      }

      for (var index = 0; index < function.Parameters.Count; ++index)
        if (function.Parameters[index].Type.IsArray)
          shown.Add(Show(function.Parameters[index].Type, "a" + index.ToString(CultureInfo.InvariantCulture)));

      text.Append("        ").Append(string.Join(" + \" | \" + ", shown)).Append('\n');
      text.Append("    }\n");
    }

    text.Append("    else -> throw IllegalStateException(\"no function \" + p[0])\n}\n");
    return text.ToString();
  }

  private const string Support = """
    private fun showDouble(d: Double): String {
        if (d.isNaN()) return "NaN"
        if (Math.abs(d) <= 9007199254740991.0 && kotlin.math.truncate(d) == d && !(d == 0.0 && 1.0 / d < 0.0)) return d.toLong().toString()
        return "f:" + java.lang.String.format("%016x", d.toRawBits())
    }

    private fun double(text: String): Double = Double.fromBits(java.lang.Long.parseUnsignedLong(text, 16))

    private fun items(text: String): List<String> {
        val inner = text.substring(1, text.length - 1)
        return if (inner.isEmpty()) emptyList() else inner.split(',')
    }

    private fun trap(e: Throwable): String? {
        val name = e.javaClass.simpleName
        return when {
            name == "DivideByZeroException" -> "divide by zero"
            name == "OverflowException" -> "integer overflow"
            name == "ArgumentOutOfRangeException" -> "argument out of range"
            name == "FormatException" -> "invalid format"
            e is ArithmeticException && (e.message == null || e.message == "/ by zero") -> "divide by zero"
            e is ArithmeticException && (e.message == "integer overflow" || e.message == "long overflow") -> "integer overflow"
            e is ArithmeticException -> "invalid operation"
            e is NegativeArraySizeException -> "integer overflow"
            e is IndexOutOfBoundsException -> "index out of range"
            e is NullPointerException -> "null reference"
            e is ClassCastException -> "invalid cast"
            e is java.util.ConcurrentModificationException -> "collection modified"
            e is NoSuchElementException -> "key not found"
            e is IllegalStateException -> if (e.message == "collection modified") "collection modified" else "missing value"
            e is IllegalArgumentException && (e.message == "duplicate key" || e.message == "unknown name") -> e.message
            e is IllegalArgumentException -> "argument out of range"
            else -> null
        }
    }

    fun main(args: Array<String>) {
        val out = StringBuilder()
        for (line in java.io.File(args[0]).readLines()) {
            if (line.isEmpty()) continue
            val outcome = try {
                call(line.split(' '))
            } catch (e: Throwable) {
                "trap: " + (trap(e) ?: throw e)
            }
            out.append(outcome).append('\n')
        }
        print(out)
    }


    """;

  /// <summary>The Kotlin expression that reads a value of a type from its text.</summary>
  private static string Parse(IrType type, string text) => type switch {
    { IsArray: true, Element: { } element } => $"items({text}).map {{ {Parse(element, "it")} }}.{ArrayFactory(element)}()",
    { Kind: IrTypeKind.Bool } => $"{text}.toBoolean()",
    { Kind: IrTypeKind.F64 } => $"double({text})",
    { Kind: IrTypeKind.F32 } => $"double({text}).toFloat()",
    _ when type.Integral.IsInteger => $"{text}.to{Scalar(type.Integral)}()",
    _ => throw new ArgumentException($"the driver reads no {type}", nameof(type))
  };

  /// <summary>The conversion of a list of elements to the primitive array the backend holds them in.</summary>
  private static string ArrayFactory(IrType element) => element.Integral.Kind switch {
    IrTypeKind.U8 => "map { it.toByte() }.toByteArray",
    IrTypeKind.U16 => "map { it.toShort() }.toShortArray",
    IrTypeKind.U32 => "map { it.toInt() }.toIntArray",
    IrTypeKind.U64 => "map { it.toLong() }.toLongArray",
    _ => "to" + Scalar(element.Integral) + "Array"
  };

  private static string Scalar(IrType type) => type.Kind switch {
    IrTypeKind.Bool => "Boolean",
    IrTypeKind.I8 => "Byte",
    IrTypeKind.U8 => "UByte",
    IrTypeKind.I16 => "Short",
    IrTypeKind.U16 => "UShort",
    IrTypeKind.I32 => "Int",
    IrTypeKind.U32 => "UInt",
    IrTypeKind.I64 => "Long",
    IrTypeKind.U64 => "ULong",
    IrTypeKind.F32 => "Float",
    _ => "Double"
  };

  /// <summary>The Kotlin expression that shows a value of a type as <see cref="PrototypeFixture.Show(object?)"/> does.</summary>
  private static string Show(IrType type, string value) => type switch {
    { IsArray: true, Element: { } element } => $"\"[\" + {value}.joinToString(\",\") {{ {Show(element, Element(element, "it"))} }} + \"]\"",
    { Kind: IrTypeKind.F64 } => $"showDouble({value})",
    { Kind: IrTypeKind.F32 } => $"showDouble({value}.toDouble())",
    { IsString: true } => value,
    { IsStruct: true, Declaration: IrStructType structure } => "\"{\" + " + string.Join(" + \",\" + ", structure.Fields.Select(field => Show(field.Type, $"{value}.{Polypiler.Core.Backends.Kotlin.KotlinNaming.Camel(field.Name)}"))) + " + \"}\"",
    _ => $"{value}.toString()"
  };

  /// <summary>An element of a primitive array as the value of its IR type: an unsigned one from the signed type the array holds.</summary>
  private static string Element(IrType element, string value) => element.Integral.IsInteger && !element.Integral.IsSigned ? $"{value}.to{Scalar(element.Integral)}()" : value;

  /// <summary>A call as the driver reads it: the function and its arguments.</summary>
  public static string Line(PrototypeCall call) => string.Join(' ', call.Arguments.Select(Encode).Prepend(call.Method));

  private static string Encode(object argument) => argument switch {
    Array array => "[" + string.Join(",", array.Cast<object>().Select(Encode)) + "]",
    bool truth => truth ? "true" : "false",
    float or double => BitConverter.DoubleToInt64Bits(System.Convert.ToDouble(argument, CultureInfo.InvariantCulture)).ToString("x16", CultureInfo.InvariantCulture),
    char unit => ((int)unit).ToString(CultureInfo.InvariantCulture),
    _ => System.Convert.ToString(argument, CultureInfo.InvariantCulture)!
  };

  private static readonly Lazy<JvmCommands> _commands = new(() => new JvmCommands(Toolchains));

  /// <summary>The commands of the Kotlin/Java layer over the repository lock.</summary>
  public static JvmCommands Commands => _commands.Value;

  /// <summary>
  /// Compiles units, each with its driver, into one runnable jar with warnings as errors; fails the
  /// test with the compiler's messages when it rejects them.
  /// </summary>
  /// <param name="units">The units, each in a package of its own.</param>
  /// <param name="options">Further options of <c>kotlinc</c>, such as a profile's.</param>
  /// <returns>The bytes of the jar.</returns>
  public static async Task<ReadOnlyMemory<byte>> BuildAsync(IReadOnlyList<KotlinUnit> units, IReadOnlyList<string>? options = null) {
    var (jar, messages) = await TryBuildAsync(units, options);
    Assert.That(jar, Is.Not.Null, () => "kotlinc failed: " + messages + "\n" + string.Join("\n----\n", units.Select(unit => unit.Source)));
    return jar!.Value;
  }

  /// <summary>Compiles units as <see cref="BuildAsync"/> does without failing the test.</summary>
  /// <param name="units">The units, each in a package of its own.</param>
  /// <param name="options">Further options of <c>kotlinc</c>.</param>
  /// <returns>The bytes of the jar, or <see langword="null"/> and the compiler's messages.</returns>
  public static async Task<(ReadOnlyMemory<byte>? Jar, string Messages)> TryBuildAsync(IReadOnlyList<KotlinUnit> units, IReadOnlyList<string>? options = null) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    foreach (var unit in units) {
      files[$"{unit.Package}/Unit.kt"] = Encoding.UTF8.GetBytes(unit.Source);
      files[$"{unit.Package}/PolypilerDriver.kt"] = Encoding.UTF8.GetBytes(Source(unit));
    }

    var compile = new ProcessSpec(JvmCommands.Kotlinc, [.. files.Keys.Order(StringComparer.Ordinal), "-Werror", "-include-runtime", .. options ?? [], "-d", JvmCommands.Jar]);
    if (Commands.JdkHome is { } home)
      compile = compile with { Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["JAVA_HOME"] = home } };

    var limits = new RunLimits(TimeSpan.FromMinutes(10), RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes);
    var plan = new RunPlan(files, [compile], new ProcessSpec(JvmCommands.Java, "-version"), limits, TrustLevel.Trusted) { Collect = [JvmCommands.Jar] };
    var result = await Commands.RunAsync(plan, Host);
    // Two returns, not a conditional: one would take the type of the jar's branch, and null would become an empty jar.
    if (result.Outcome == RunOutcome.Completed)
      return (result.Collected[JvmCommands.Jar], "");

    return (null, string.Join("\n", result.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}\n{diagnostic.Cause}")) + "\n" + Encoding.UTF8.GetString(result.Stderr.Span));
  }

  /// <summary>The options of the JVM that runs the drivers: those a <c>java</c> of its own had, so that deep recursion meets the same limit.</summary>
  private static readonly string[] Options = [JvmCommands.NoPerfData, "-Xss64m"];

  /// <summary>The <c>java</c> of the pinned JDK, or the one on the path.</summary>
  private static string Java => Commands.JdkHome is { } home ? Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java") : JvmCommands.Java;

  /// <summary>Runs calls of a unit in a jar <see cref="BuildAsync"/> made and returns one outcome per call.</summary>
  /// <param name="jar">The jar.</param>
  /// <param name="package">The package of the unit.</param>
  /// <param name="calls">The calls, by the IR names of the functions.</param>
  /// <returns>The outcomes, in the order of the calls.</returns>
  public static async Task<IReadOnlyList<string>> OutcomesAsync(ReadOnlyMemory<byte> jar, string package, IReadOnlyList<PrototypeCall> calls) {
    var (outcomes, failure) = await TryOutcomesAsync(jar, package, calls);
    if (failure is not null)
      Assert.Fail(failure);

    return outcomes!;
  }

  /// <summary>Runs calls as <see cref="OutcomesAsync"/> does without failing the test.</summary>
  /// <inheritdoc cref="OutcomesAsync"/>
  /// <returns>The outcomes, in the order of the calls, or <see langword="null"/> and why there are none.</returns>
  public static async Task<(IReadOnlyList<string>? Outcomes, string? Failure)> TryOutcomesAsync(ReadOnlyMemory<byte> jar, string package, IReadOnlyList<PrototypeCall> calls) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-kotlin-driver-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    JvmRun run;
    try {
      var jarFile = Path.Combine(directory, JvmCommands.Jar);
      var callsFile = Path.Combine(directory, "calls.txt");
      await File.WriteAllBytesAsync(jarFile, jar);
      await File.WriteAllTextAsync(callsFile, string.Concat(calls.Select(call => Line(call) + "\n")));
      // The driver of every unit is the file class of its PolypilerDriver.kt, in the unit's package.
      run = await Task.Run(() => JvmWorker.ExecuteOn(Java, Options, package + ".PolypilerDriverKt", jarFile, [callsFile]));
    } catch (JvmWorkerFailure failure) {
      return (null, $"java failed: {failure.Message}");
    } finally {
      Directory.Delete(directory, true);
    }

    if (run.ExitCode != 0)
      return (null, $"java failed: the driver ended with exit code {run.ExitCode}\n{run.Errors}");

    var outcomes = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    return outcomes.Length == calls.Count ? (outcomes, null) : (null, $"the driver printed {outcomes.Length} outcomes for {calls.Count} calls");
  }

}

/// <summary>
/// One jar for many units that each test reads alone (#3574): a <c>kotlinc</c> start-up costs about 14 s
/// on a runner, so the units are compiled by one call. A unit the compiler rejects is found by the
/// paths of its files in the messages and fails only the tests that ask for it, with those messages;
/// the others get a jar of the rest, or, when the messages name no unit, a compile of their own.
/// </summary>
/// <param name="units">The units, each in a package of its own.</param>
internal sealed class KotlinSharedBuild(IReadOnlyList<KotlinUnit> units) {

  private readonly Lazy<Task<(ReadOnlyMemory<byte>? Jar, IReadOnlyDictionary<string, string> Rejected)>> _build = new(() => Build(units));

  /// <summary>The jar that holds <paramref name="unit"/>; fails the test with the compiler's messages when it rejected the unit.</summary>
  /// <param name="unit">One of the units.</param>
  /// <returns>The bytes of the jar.</returns>
  public async Task<ReadOnlyMemory<byte>> JarOf(KotlinUnit unit) {
    var (jar, rejection) = await this.TryJarOf(unit);
    if (rejection is not null)
      Assert.Fail(rejection);

    return jar ?? await KotlinDriver.BuildAsync([unit]);
  }

  /// <summary>The jar that holds <paramref name="unit"/> without failing the test.</summary>
  /// <param name="unit">One of the units.</param>
  /// <returns>The jar, or <see langword="null"/> when the unit needs a compile of its own; the compiler's messages when it rejected the unit.</returns>
  public async Task<(ReadOnlyMemory<byte>? Jar, string? Rejection)> TryJarOf(KotlinUnit unit) {
    var (jar, rejected) = await this._build.Value;
    return rejected.TryGetValue(unit.Package, out var messages) ? (null, $"kotlinc rejected the unit '{unit.Package}':\n{messages}") : (jar, null);
  }

  /// <summary>The packages whose files the messages name, each with the lines that name them.</summary>
  /// <param name="units">The units compiled.</param>
  /// <param name="messages">The compiler's messages.</param>
  /// <returns>The rejected units by package.</returns>
  public static IReadOnlyDictionary<string, string> Rejected(IReadOnlyList<KotlinUnit> units, string messages) {
    var lines = messages.Split('\n');
    var rejected = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var unit in units) {
      var named = lines.Where(line => Names(line, unit.Package)).ToArray();
      if (named.Length > 0)
        rejected[unit.Package] = string.Join("\n", named);
    }

    return rejected;
  }

  private static bool Names(string line, string package) {
    foreach (var file in (string[])[$"{package}/Unit.kt", $"{package}/PolypilerDriver.kt"]) {
      var at = line.IndexOf(file, StringComparison.Ordinal);
      // A message of the compiler gives the file a position, path:line:column; the runner's summary quotes the command line without one.
      if (at >= 0 && (at == 0 || line[at - 1] is '/' or '\\' or ' ' or '\t') && at + file.Length < line.Length && line[at + file.Length] == ':')
        return true;
    }

    return false;
  }

  private static async Task<(ReadOnlyMemory<byte>? Jar, IReadOnlyDictionary<string, string> Rejected)> Build(IReadOnlyList<KotlinUnit> units) {
    var (jar, messages) = await KotlinDriver.TryBuildAsync(units);
    if (jar is not null)
      return (jar, new Dictionary<string, string>(StringComparer.Ordinal));

    var rejected = Rejected(units, messages);
    if (rejected.Count == 0)
      return (null, rejected);

    var rest = units.Where(unit => !rejected.ContainsKey(unit.Package)).ToArray();
    return (rest.Length == 0 ? null : (await KotlinDriver.TryBuildAsync(rest)).Jar, rejected);
  }

}
