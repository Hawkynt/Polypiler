using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The files of <c>be-cpp-references.feature</c> (#3518) and <c>be-cpp-returned-choices.feature</c> (#3532) in
/// <c>tests/features/lang/cpp</c>: <c>polypiler translate</c> from C#, the text of the C++, the build with every warning an error and the run under the address sanitizer.
/// </summary>
[Binding, Scope(Feature = "C++ takes a parameter passed by reference as a reference"), Scope(Feature = "C++ returns a choice of arrays by two returns")]
public sealed class CppReferenceSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-references-").FullName;
  private string _standard = "-std=c++20";

  private string Source => Path.Combine(this._folder, "out", "refs.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  private void Write(string members, string usings = "") => File.WriteAllText(Path.Combine(this._folder, "Refs.cs"), $"{usings}public static class Refs {{\n{members}\n}}\n");

  [Given(@"^the C# file that reads bytes with a position passed by ref$")]
  public void TheReader() => this.Write("""
      public static int F(byte[] d) { var at = 0; return Read(d, ref at) + Read(d, ref at) * 10 + at * 100; }
      private static int Read(byte[] d, ref int at) { if (at >= d.Length) return 0; var v = d[at]; at += v < 128 ? 1 : 2; return v; }
    """);

  [Given("^the C# file that replaces an array while a reference to its element is held$")]
  public void TheReplaced() => this.Write("""
      public static int F(byte[] d) { var a = new int[] { d[0], d[1] }; Swap(ref a[1], ref a); return a[0] * 10 + a.Length; }
      private static void Swap(ref int x, ref int[] a) { a = new int[] { 0, 0, 0 }; x += 5; a[0] = x; }
    """);

  [Given("^the C# file that passes an element of an array of bool by ref$")]
  public void TheBits() => this.Write("""
      public static bool F(int n) { var a = new bool[n]; Turn(ref a[0]); return a[0]; }
      private static void Turn(ref bool x) { x = !x; }
    """);

  [Given("^the C# file that mixes two elements of a span passed by ref$")]
  public void TheSpan() => this.Write("""
      public static int F(byte[] d) { System.Span<int> s = new int[] { d[0], d[1] }; Mix(ref s[0], ref s[1]); return s[0] * 10 + s[1]; }
      private static void Mix(ref int x, ref int y) { x += y; y = x + 1; }
    """);

  [Given("^the C# file that replaces the array behind a span while a reference to its element is held$")]
  public void TheReplacedSpan() => this.Write("""
      public static int F(byte[] d) { var a = new int[] { d[0], d[1] }; return Swap(ref a.AsSpan()[0], ref a) * 10 + a.Length; }
      private static int Swap(ref int x, ref int[] a) { a = new int[] { 0, 0, 0 }; x += 5; return x; }
    """, "using System;\n");

  [Given("^the C# file that passes an element of a span of bool by ref$")]
  public void TheSpanOfBits() => this.Write("""
      public static bool F(int n) { System.Span<bool> a = new bool[n]; Turn(ref a[0]); return a[0]; }
      private static void Turn(ref bool x) { x = !x; }
    """);

  [Given("^the C# file that returns its buffer or a part of it$")]
  public void TheBuffer() => this.Write("""
      public static byte[] G(byte[] d, int n) { var r = new byte[d.Length]; for (var i = 0; i < n; ++i) r[i] = d[i]; return n == r.Length ? r : new byte[] { d[0] }; }
      public static int F(byte[] d) { return G(d, 2).Length * 10 + G(d, 1)[0]; }
    """);

  [Given("^the C# file that returns an array a variable names too$")]
  public void TheShared() => this.Write("""
      public static byte[] G(byte[] d) { var r = new byte[] { 5 }; var s = r; r[0] = d[0]; s[0] += 6; return d.Length > 1 ? r : s; }
      public static int F(byte[] d) { return G(d)[0]; }
    """);

  private (int ExitCode, string Output) Translated(params string[] options)
    => Toolchain.RunPolypiler(this._folder, ["translate", "Refs.cs", "--from", "csharp", "--to", "cpp", "--output", "out", .. options]);

  [When(@"^it is translated to C\+\+ with ""--profile (.*)""$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = this.Translated("--profile", profile);
    Assert.That(exitCode, Is.Zero, output);
  }

  [When(@"^it is translated to C\+\+ it is refused with ""(.*)""$")]
  public void Refused(string message) {
    var (exitCode, output) = this.Translated();
    Assert.That(exitCode, Is.Not.Zero);
    Assert.That(output, Does.Contain(message));
  }

  [Then(@"^the C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^""F"" of it gives (\d+) for the bytes 1 and 2$")]
  public void Gives(int expected) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, "#include \"refs.hpp\"\n#include <iostream>\n\nint main() {\n  std::cout << refs::f({1, 2});\n}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-fsanitize=address,undefined", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{expected}")), run.StandardError);
  }

}
