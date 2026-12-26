using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-single-evaluation.feature</c> (#3382): <c>polypiler translate</c>, then
/// the pinned g++ with every warning an error - on Linux with the sanitizers, which end a program whose range has the
/// ends of two vectors.
/// </summary>
[Binding, Scope(Feature = "C++ evaluates an operand once")]
public sealed class CppSingleEvaluationSteps : IDisposable {

  private const string Source = """
    using System;
    public static class Once {
      [Flags] public enum Marks { None = 0, First = 1, Second = 2 }
      private static int _calls;
      private static int[] _held = { 1, 2, 3 };
      private static char[] _units = { 'a', 'b', 'c' };
      private static int[] Made() { ++_calls; return new int[] { 1, 2, 3 }; }
      private static int[] Held() { ++_calls; return _held; }
      private static char[] Units() { ++_calls; return _units; }
      private static Marks Mark() { ++_calls; return Marks.Second; }
      private static int Digits(int[] values) {
        int digits = _calls * 10 + values.Length;
        for (int i = 0; i < values.Length; ++i)
          digits = digits * 10 + values[i];
        return digits;
      }
      public static int CopyOfMade() { int[] copy = Made().AsSpan().ToArray(); return Digits(copy); }
      public static int CopyOfHeld() { int[] copy = Held().AsSpan().ToArray(); copy[0] = 9; return Digits(copy) * 10 + _held[0]; }
      public static int FillOfView() { Held().AsSpan().Fill(7); return Digits(_held); }
      public static int FillOfArray() { Array.Fill(Held(), 6); return Digits(_held); }
      public static int ClearOfArray() { Array.Clear(Held()); return Digits(_held); }
      public static int FillOfNamed() { int[] named = Made(); Array.Fill(named, 5); return Digits(named); }
      public static int Text() { string text = new string(Units()); return _calls * 10 + text.Length; }
      public static int Flag() { Marks marks = Marks.First | Marks.Second; return marks.HasFlag(Mark()) ? _calls : 0; }
    }
    """;

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-once-").FullName;
  private string _profile = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the C# functions that count the evaluations of an operand$")]
  public void TheSource() => File.WriteAllText(Path.Combine(this._folder, "Once.cs"), Source);

  [When("^they are translated to C\\+\\+ for \"(.*)\"$")]
  public void Translate(string profile) {
    this._profile = profile;
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Once.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^\"(.*)\" gives (\\d+)$")]
  public void Gives(string function, string value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"once.hpp\"\n#include <iostream>\n\nint main() {{ std::cout << once::{function}(); }}\n");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];
    var built = new ProcessRunner().Run(["g++", this._profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal), "-Wall", "-Wextra", "-Werror", .. sanitizers, "-o", program, main, Path.Combine(this._folder, "out", "once.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, value)), run.StandardError);
  }

  [Then("^the function \"(.*)\" contains \"(.*)\" and not \"(.*)\"$")]
  public void Contains(string function, string code, string other) {
    var source = File.ReadAllText(Path.Combine(this._folder, "out", "once.cpp"));
    var start = source.LastIndexOf($" {function}(", StringComparison.Ordinal);
    Assert.That(source[start..source.IndexOf("\n}\n", start, StringComparison.Ordinal)], Does.Contain(code).And.Not.Contain(other));
  }

}
