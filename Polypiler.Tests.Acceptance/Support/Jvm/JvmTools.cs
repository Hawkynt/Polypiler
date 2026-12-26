using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Acceptance.Support.Jvm;

/// <summary>
/// What the scenarios of the JVM backend ask of a JDK, in a <see cref="JvmWorker"/> instead of a process for each tool
/// (#3450): the run of a harness and the listing of classes. The JDK is that of the <c>java</c> on the path, the one
/// <see cref="Infra.RequiresToolchainAttribute"/> compares with the lock, and not the JDK the unit tests take.
/// </summary>
internal static class JvmTools {

  /// <summary>Compiles <c>Harness.java</c> of a directory and runs it with every class verified; fails the test when either fails.</summary>
  /// <param name="directory">The directory of the source, which its classes are written to.</param>
  /// <param name="classPath">What it is compiled and run against; the directory itself when not given, else its class is kept in a directory of its own.</param>
  /// <returns>What it printed, with <c>\n</c> between the lines and nothing around them.</returns>
  public static string Harness(string directory, string? classPath = null) {
    var output = classPath is null ? directory : Directory.CreateDirectory(Path.Combine(directory, "harness")).FullName;
    var path = classPath is null ? directory : classPath + Path.PathSeparator + output;
    return Succeeds("Harness", path, "-cp", path, "-d", output, Path.Combine(directory, "Harness.java"));
  }

  /// <summary>Compiles a source file into the directory it is in.</summary>
  /// <param name="directory">The directory.</param>
  /// <param name="file">The name of the file.</param>
  public static void Compile(string directory, string file) => Succeeds(null, directory, "-cp", directory, "-d", directory, Path.Combine(directory, file));

  /// <summary>What <c>javap</c> prints of the classes of a directory.</summary>
  /// <param name="directory">The directory.</param>
  /// <param name="arguments">The options, and the names of class files of the directory.</param>
  /// <returns>The listing, with <c>\n</c> between the lines and nothing around them.</returns>
  public static string Listing(string directory, params string[] arguments) {
    var work = Directory.CreateTempSubdirectory("polypiler-javap-").FullName;
    try {
      var given = arguments.Select(argument => argument.EndsWith(".class", StringComparison.Ordinal) ? Path.Combine(directory, argument) : argument);
      var literals = string.Join(", ", given.Select(argument => $"\"{argument.Replace(@"\", @"\\", StringComparison.Ordinal)}\""));
      var source = Path.Combine(work, "Listing.java");
      File.WriteAllText(source, $$"""
        public class Listing {
          public static void main(String[] args) {
            int exit = java.util.spi.ToolProvider.findFirst("javap").orElseThrow().run(System.out, System.err, {{literals}});
            if (exit != 0) throw new IllegalStateException("javap ended with " + exit);
          }
        }
        """);
      return Succeeds("Listing", work, "-d", work, source);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string? mainClass, string classPath, params string[] javac) {
    var run = JvmWorker.RunOn("java", mainClass, classPath, javac);
    Assert.That(run.ExitCode, Is.Zero, run.Errors + run.Output);
    return run.Output.ReplaceLineEndings("\n").Trim();
  }

}
