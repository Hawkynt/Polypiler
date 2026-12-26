using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Batch;

/// <summary>Compares generated Batch scripts with the original C# on native Windows.</summary>
[TestFixture, Layer("core"), Category("Acceptance"), Category("EndToEnd")]
public sealed class BatchBackendTests {

  private static string Fixture(params string[] parts)
    => Path.Combine([PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", .. parts]);

  [Test, RequiresToolchain("cmd")]
  public void CountdownMatchesTheCSharpKernelOnNativeWindows() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("This test needs native Windows cmd.exe.");

    Verify(File.ReadAllText(Fixture("countdown.cs")), 42);
  }

  [Test, RequiresToolchain("cmd")]
  public void BitwiseFixtureMatchesCSharpOnNativeWindows() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("This test needs native Windows cmd.exe.");

    Verify(File.ReadAllText(Fixture("bitwise.cs")), 3);
  }

  [Test, RequiresToolchain("cmd")]
  public void ConsoleOutputFixtureMatchesStdoutHashAndStatusOnNativeWindows() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("This test needs native Windows cmd.exe.");

    var source = File.ReadAllText(Fixture("console-output.cs"));
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName);
      var run = NativeRun(output.FullName, Path.GetFileName(script));
      Assert.That(run.ExitCode, Is.EqualTo(42));
      Assert.That(run.StandardError, Is.Empty);
      var sha = Convert.ToHexStringLower(SHA256.HashData(run.StandardOutput));
      Assert.That(sha, Is.EqualTo("7fe52560bc51f640ece2d6c204838c52497bfc2e5d560894a1496ee71e4526ff"));
    } finally {
      output.Delete(recursive: true);
    }
  }

  [Test, RequiresToolchain("cmd")]
  public void ArrayAliasFixtureMatchesCSharpOnNativeWindows() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("This test needs native Windows cmd.exe.");

    var source = File.ReadAllText(Fixture("array-alias.cs"));
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName);
      var run = NativeRun(output.FullName, Path.GetFileName(script));
      Assert.That(run.ExitCode, Is.EqualTo(72));
      Assert.That(run.StandardOutput, Is.Empty);
      Assert.That(run.StandardError, Is.Empty);
    } finally {
      output.Delete(recursive: true);
    }
  }

  [TestCase(false)]
  [TestCase(true)]
  [RequiresToolchain("cmd")]
  public void MapAliasFixtureMatchesCompiledCSharpOnNativeWindows(bool optimize) {
    var source = File.ReadAllText(Fixture("map-alias.cs"));
    var original = GeneratedCSharp.CompileSource(source);
    var expected = (int)original.Method("Run").Invoke(null, null)!;
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName, optimize);
      var run = NativeRun(output.FullName, Path.GetFileName(script));
      Assert.That(run.ExitCode, Is.EqualTo(expected).And.EqualTo(42));
      Assert.That(run.StandardOutput, Is.Empty);
      Assert.That(run.StandardError, Is.Empty);
    } finally {
      output.Delete(recursive: true);
    }
  }

  [TestCase(0)]
  [TestCase(1)]
  [RequiresToolchain("cmd")]
  public void OrdinalUnicodeKeysMatchCompiledCSharpOnNativeWindows(int selector) {
    var source = $$"""
      using System.Collections.Generic;
      public static class Kernel {
        public static int Run() {
          var map = new Dictionary<string, int> { ["\u00e9"] = 0, ["e\u0301"] = 2, ["\0"] = 3 };
          int selector = {{selector}};
          string key = selector > 0 ? "\u00e9" : "e\u0301";
          if (!map.ContainsKey(key) || map[key] != (selector > 0 ? 0 : 2)) return 99;
          map[key] = 40;
          return map[key] + map.Count - 1;
        }
      }
      """;
    Verify(source, 42);
  }

  [Test, RequiresToolchain("cmd")]
  public void MapSlotsIgnoreAmbientValuesAndRestoreTheCaller() {
    const string source = """
      using System.Collections.Generic;
      public static class Kernel {
        public static int Run() {
          var map = new Dictionary<string, int>();
          if (map.ContainsKey("missing")) return 99;
          map.Add("present", 0);
          return map.ContainsKey("present") ? 42 : 98;
        }
      }
      """;
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName);
      const string driver = "driver.bat";
      File.WriteAllText(Path.Combine(output.FullName, driver), "@echo off\r\n"
        + "set \"_ply_m1_k0=ambient\"\r\nset \"_ply_m1_k1=ambient\"\r\n"
        + $"call {Path.GetFileName(script)}\r\n"
        + "set \"status=%errorlevel%\"\r\n"
        + "if not \"%_ply_m1_k0%\"==\"ambient\" exit /b 100\r\n"
        + "if not \"%_ply_m1_k1%\"==\"ambient\" exit /b 101\r\nexit /b %status%\r\n");
      var run = NativeRun(output.FullName, driver);
      Assert.That(run.ExitCode, Is.EqualTo(42));
      Assert.That(run.StandardOutput, Is.Empty);
      Assert.That(run.StandardError, Is.Empty);
    } finally {
      output.Delete(recursive: true);
    }
  }

  [TestCase("1", "DuplicateKey")]
  [TestCase("map[\"missing\"]", "KeyNotFound")]
  [RequiresToolchain("cmd")]
  public void MapAddChecksItsValueBeforeDuplicateDetection(string value, string trap) {
    var source = $$"""
      using System.Collections.Generic;
      public static class Kernel {
        public static int Run() {
          var map = new Dictionary<string, int>();
          map.Add("same", 0);
          map.Add("same", {{value}});
          return 0;
        }
      }
      """;
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName);
      var run = NativeRun(output.FullName, Path.GetFileName(script));
      Assert.That(run.ExitCode, Is.EqualTo(97));
      Assert.That(run.StandardOutput, Is.Empty);
      Assert.That(run.StandardError, Does.Contain($"PLY_BATCH_TRAP={trap}"));
    } finally {
      output.Delete(recursive: true);
    }
  }

  [TestCase(-2147483648)]
  [TestCase(-1)]
  [TestCase(3)]
  [TestCase(2147483647)]
  [RequiresToolchain("cmd")]
  public void ArrayBoundsTrapReportsDistinctMarkerAndStatus97OnNativeWindows(int badIndex) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("This test needs native Windows cmd.exe.");

    var source = $"public static class Kernel {{ public static int Run() {{ int[] a = [97, 20, 30]; int i = {badIndex}; return a[i]; }} }}";
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName);
      var run = NativeRun(output.FullName, Path.GetFileName(script));
      Assert.That(run.ExitCode, Is.EqualTo(97));
      Assert.That(run.StandardError, Does.Contain("PLY_BATCH_TRAP=IndexOutOfRange"));
    } finally {
      output.Delete(recursive: true);
    }
  }

  [Test, RequiresToolchain("cmd")]
  public void ValidReturn97LeavesStderrEmptyOnNativeWindows() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("This test needs native Windows cmd.exe.");

    const string source = "public static class Kernel { public static int Run() { int[] a = [97, 20, 30]; int i = 0; return a[i]; } }";
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName);
      var run = NativeRun(output.FullName, Path.GetFileName(script));
      Assert.That(run.ExitCode, Is.EqualTo(97));
      Assert.That(run.StandardError, Is.Empty);
    } finally {
      output.Delete(recursive: true);
    }
  }

  [TestCase("int x = 2147483647; return unchecked(x + 1);", int.MinValue)]
  [TestCase("int x = -2147483648; return x;", int.MinValue)]
  [TestCase("int x = -2, y = -1; if (x < y) return 2147483647; return 0;", int.MaxValue)]
  [TestCase("int x = -1, y = 0; if (x >= y) return 1; return 0;", 0)]
  [TestCase("int x = 0; while (x < 0) x += 1; return x;", 0)]
  [TestCase("int x = 0; do { x += 1; } while (x < 2); return x;", 2)]
  [TestCase("int sum = 0; for (int i = 0; i < 4; i += 1) { if (i == 0) continue; if (i != 2) sum += i; else break; } return -sum;", -1)]
  [TestCase("int n = 0; do { n += 1; } while (n >= 2); return n;", 1)]
  [TestCase("int n = int.MinValue; if (n > -1) return 42; if (n <= -1) return n; return 0;", int.MinValue)]
  [TestCase("while (true) { break; } return 1;", 1)]
  [TestCase("int x = 1, y = 2; x = (x + 1) + (y - 1); if ((x - 1) * (x + 1) >= (x + 2) * (x - 2)) return -x; return x;", -3)]
  [TestCase("int acc = 0; for (int i = -1; i <= 2; i += 1) { switch (i) { case -1: acc += 10; break; case 0: continue; case 1: acc += 20; break; default: acc += 3; break; } } return acc;", 33)]
  [TestCase("int x = int.MinValue; int c = 0; return (x >>> c) ^ (x >> 31);", int.MaxValue)]
  [TestCase("int x = 1; int c = 32; return (x << c) + (x << -1);", int.MinValue + 1)]
  [RequiresToolchain("cmd")]
  public void SignedStatusAndControlFlowMatchCSharp(string body, int expected)
    => Verify($"public static class Kernel {{ public static int Run() {{ {body} }} }}", expected);

  [Test, RequiresToolchain("cmd")]
  public void LegalizedIntegerAndStringIntrinsicsMatchCSharpOnNativeWindows() {
    const string source = """
      using System;
      using System.Buffers.Binary;
      using System.Numerics;
      public enum Tint { Red = 1, Green = 2, Blue = 4 }
      public static class Kernel {
        public static int Run() {
          int log = BitOperations.Log2(64u);
          uint swapped = BinaryPrimitives.ReverseEndianness(0x01020304u);
          byte[] buf = [0x01, 0x02, 0x03, 0x04];
          int be = BinaryPrimitives.ReadInt32BigEndian(buf);
          string hex = $"{255:X4}";
          int parsed = int.Parse(" -12 ");
          string trimmed = "  ab  ".Trim();
          string padded = trimmed.PadLeft(4, '0');
          string[] parts = "x,y,z".Split(',');
          string joined = string.Join("-", parts);
          bool ends = joined.EndsWith("z", StringComparison.Ordinal);
          int last = "ababa".LastIndexOf("ba", StringComparison.Ordinal);
          string rep = "foo bar foo".Replace("foo", "qux", StringComparison.Ordinal);
          string[] names = Enum.GetNames<Tint>();
          Tint[] values = Enum.GetValues<Tint>();
          return log + (swapped == 0x04030201u ? 10 : 0) + (be == 0x01020304 ? 10 : 0)
            + (hex == "00FF" ? 5 : 0) + parsed + padded.Length + joined.Length + (ends ? 1 : 0)
            + last + rep.Length + names.Length + (int)values[2];
        }
      }
      """;
    Verify(source, 50);
  }

  /// <summary>
  /// The pure-cmd IEEE 754 soft float and the legalized math of #1762, one kernel per case so that each
  /// <c>cmd.exe</c> run stays well inside <see cref="NativeRunMilliseconds"/> (#3376). Each kernel returns a value
  /// that depends on every result it computes, so none of them can be dropped. <see cref="NativeRun"/> writes each
  /// run's time to the test output. Measured on windows-latest (Windows Server 2025, image win25-vs2026
  /// 20261213.340) in run 51895342349, job 160454487921, as the <c>cmd.exe</c> run and the whole test:
  /// arithmetic 269 ms and 0.40 s; <c>Sqrt</c>, <c>Floor</c>, <c>Ceiling</c> and <c>Round</c> 277 ms and 0.37 s;
  /// <c>double.Parse</c> and <c>float</c> 478 ms and 0.60 s; <c>Sin</c> and <c>Cos</c> 1398 ms and 1.60 s.
  /// </summary>
  [TestCase("double a = 1.5; double b = 2.25; double sum = a + b; double prod = sum * 4.0; double quot = prod / 3.0; return (int)quot + (int)prod + (int)sum;", 23, TestName = "SoftwareFloatArithmeticMatchesCSharpOnNativeWindows")]
  [TestCase("return (int)Math.Sqrt(9.0) + (int)Math.Floor(-1.25) + (int)Math.Ceiling(1.25) + (int)Math.Round(2.5);", 5, TestName = "LegalizedSqrtFloorCeilingRoundMatchCSharpOnNativeWindows")]
  [TestCase("double parsed = double.Parse(\" 4.5 \"); float f = (float)1.5 + 0.5f; return (int)(parsed * 2.0) + (int)f;", 11, TestName = "SoftwareDoubleParseAndFloatMatchCSharpOnNativeWindows")]
  [TestCase("return (int)Math.Sin(0.0) + (int)Math.Cos(0.0);", 1, TestName = "SoftwareSinAndCosMatchCSharpOnNativeWindows")]
  [RequiresToolchain("cmd")]
  public void SoftwareFloatAndLegalizedMathMatchCSharp(string body, int expected)
    => Verify($"using System; public static class Kernel {{ public static int Run() {{ {body} }} }}", expected);

  [Test, RequiresToolchain("cmd")]
  public void ArbitraryPrecisionBigIntMatchesExpectedOnNativeWindows() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("This test needs native Windows cmd.exe.");

    var pA = new Polypiler.Core.IR.IrLocal("a", Polypiler.Core.IR.IrType.BigInt);
    var pB = new Polypiler.Core.IR.IrLocal("b", Polypiler.Core.IR.IrType.BigInt);
    var big1 = System.Numerics.BigInteger.Parse("1000000000000000000000");
    var big2 = System.Numerics.BigInteger.Parse("300000000000000000000");
    var fn = new Polypiler.Core.IR.IrFunction("Run", true, Polypiler.Core.IR.IrType.I32, [], [pA, pB], new([
      new Polypiler.Core.IR.IrDeclare(pA, new Polypiler.Core.IR.IrBigConst(big1)),
      new Polypiler.Core.IR.IrDeclare(pB, new Polypiler.Core.IR.IrBigConst(big2)),
      // (10^21 + 3*10^20) / (3*10^20) = 4; ((10^21 % 3*10^20) >> 50) -> check arithmetic + shifts + bitwise
      new Polypiler.Core.IR.IrReturn(new Polypiler.Core.IR.IrBinary(
        Polypiler.Core.IR.IrBinaryOp.Add,
        new Polypiler.Core.IR.IrConvert(
          Polypiler.Core.IR.IrType.I32,
          new Polypiler.Core.IR.IrBinary(
            Polypiler.Core.IR.IrBinaryOp.Divide,
            new Polypiler.Core.IR.IrBinary(Polypiler.Core.IR.IrBinaryOp.Add, new Polypiler.Core.IR.IrLocalRef(pA), new Polypiler.Core.IR.IrLocalRef(pB)),
            new Polypiler.Core.IR.IrLocalRef(pB)),
          Polypiler.Core.IR.IrConversion.Trap),
        new Polypiler.Core.IR.IrConvert(
          Polypiler.Core.IR.IrType.I32,
          new Polypiler.Core.IR.IrBinary(
            Polypiler.Core.IR.IrBinaryOp.And,
            new Polypiler.Core.IR.IrUnary(Polypiler.Core.IR.IrUnaryOp.BitNot, new Polypiler.Core.IR.IrBigConst(0)),
            new Polypiler.Core.IR.IrBigConst(38)),
          Polypiler.Core.IR.IrConversion.Trap)))
    ]));
    var module = new Polypiler.Core.IR.IrModule("BigKernel", [fn]);
    var expected = (int)Polypiler.Core.IR.IrInterpreter.Call(module, "Run", [])!;
    Assert.That(expected, Is.EqualTo(42));
    var files = Polypiler.Core.Backends.Batch.BatchEmitter.Emit(module);
    var output = Directory.CreateTempSubdirectory();
    try {
      var scriptPath = Path.Combine(output.FullName, files[0].Path);
      File.WriteAllText(scriptPath, files[0].Content);
      var run = NativeRun(output.FullName, Path.GetFileName(scriptPath));
      Assert.That(run.ExitCode, Is.EqualTo(42));
      Assert.That(run.StandardError, Is.Empty);
    } finally {
      output.Delete(recursive: true);
    }
  }

  private static string TranslateToCmd(string source, string outputDirectory, bool optimize = false) {
    var fixture = Path.Combine(outputDirectory, "Kernel.cs");
    File.WriteAllText(fixture, source);
    using var errors = new StringWriter();
    List<string> arguments = ["translate", fixture, "--from", "csharp", "--to", "batch", "--profile", "cmd", "--output", outputDirectory];
    if (!optimize)
      arguments.AddRange(["--opt", "none"]);
    var status = Program.Run([.. arguments], TextWriter.Null, errors);
    Assert.That(status, Is.Zero, errors.ToString());
    return Directory.EnumerateFiles(outputDirectory, "*.bat").Single();
  }

  private static void Verify(string source, int knownResult) {
    var original = GeneratedCSharp.CompileSource(source);
    var expected = (int)original.Method("Run").Invoke(null, null)!;
    var output = Directory.CreateTempSubdirectory();
    try {
      var script = TranslateToCmd(source, output.FullName);
      var run = NativeRun(output.FullName, Path.GetFileName(script));
      Assert.That(run.ExitCode, Is.EqualTo(expected).And.EqualTo(knownResult), $"exit code {run.ExitCode}, stderr '{run.StandardError}'");
    } finally {
      output.Delete(recursive: true);
    }
  }

  internal static int NativeStatus(string directory, string file) => NativeRun(directory, file).ExitCode;

  /// <summary>
  /// How long a native <c>cmd.exe</c> run may take: the soft-float kernels of #1762 run IEEE-754 arithmetic in
  /// pure cmd, which a loaded Windows runner needs more than 45 s for (#2973).
  /// </summary>
  private const int NativeRunMilliseconds = 180_000;

  internal static (int ExitCode, byte[] StandardOutput, string StandardError) NativeRun(string directory, string file) {
    var command = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    TestContext.Out.WriteLine($"{Environment.OSVersion}; cmd.exe {FileVersionInfo.GetVersionInfo(command).FileVersion}");
    var start = new ProcessStartInfo(command) {
      WorkingDirectory = directory,
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true
    };
    start.Environment.Remove("ERRORLEVEL");
    foreach (var argument in new[] { "/d", "/e:on", "/v:off", "/c", file })
      start.ArgumentList.Add(argument);
    var clock = Stopwatch.StartNew();
    using var shell = Process.Start(start)!;
    using var stdoutBuffer = new MemoryStream();
    var stdoutTask = shell.StandardOutput.BaseStream.CopyToAsync(stdoutBuffer);
    var stderrTask = shell.StandardError.ReadToEndAsync();
    if (!shell.WaitForExit(NativeRunMilliseconds)) {
      shell.Kill(entireProcessTree: true);
      shell.WaitForExit();
      stdoutTask.GetAwaiter().GetResult();
      var err = stderrTask.GetAwaiter().GetResult();
      var outText = System.Text.Encoding.UTF8.GetString(stdoutBuffer.ToArray());
      Assert.Fail($"Native cmd.exe timed out. stdout='{outText}' stderr='{err}'");
    }
    stdoutTask.GetAwaiter().GetResult();
    TestContext.Out.WriteLine($"cmd.exe {file} ran {clock.ElapsedMilliseconds} ms");
    return (shell.ExitCode, stdoutBuffer.ToArray(), stderrTask.GetAwaiter().GetResult());
  }

}
