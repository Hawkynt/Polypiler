using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-typed-places.feature</c> (#3595): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ names the type of a value once")]
public sealed class CppTypedPlaceSteps : IDisposable {

  /// <summary>.NET 10 gives 221, 216 and 597 for 0, 1 and 2.</summary>
  private const string Class = """
    public static class Narrow {
      static readonly byte[] Box = { 1, 2, 255 };
      static readonly sbyte[] Low = { -128, 0, 127 };
      static byte Last(byte b) { return b > 1 ? b : (byte)0; }
      public static int F(int n) {
        var a = new byte[] { 1, 2, (byte)n };
        int s = Box[n] + Low[n] + a[2] + a[0];
        System.Array.Fill(a, (byte)3);
        a[1] = 200;
        return s + a[0] + a[1] + Last(9) + Last(1) + (n > 0 ? 0 : 135);
      }
    }
    """;

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-typed-").FullName;

  private string Source => Path.Combine(this._folder, "out", "narrow.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the C# class with narrow constants$")]
  public void TheClass() => File.WriteAllText(Path.Combine(this._folder, "Narrow.cs"), Class);

  [When(@"^it is translated to C\+\+(?: and compiled with g\+\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Narrow.cs", "--from", "csharp", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the C\+\+ source contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^it prints what \.NET prints$")]
  public void Prints() {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, "#include \"narrow.hpp\"\n#include <iostream>\n\nint main() {\n  std::cout << narrow::f(0) << ' ' << narrow::f(1) << ' ' << narrow::f(2);\n}\n");
    var built = new ProcessRunner().Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, "221 216 597")));
  }

}
