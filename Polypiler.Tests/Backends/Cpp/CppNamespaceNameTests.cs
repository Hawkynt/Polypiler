using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tooling.Toolchains;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The namespace of a translation is the name of its module (#3265). The C and POSIX libraries declare their names in
/// the global namespace, where a namespace of the same name does not compile: such a first segment gets a suffix.
/// </summary>
[TestFixture]
public sealed class CppNamespaceNameTests {

  private static string NamespaceOf(string module, string? given = null) {
    var header = CppEmitter.Emit(Module(module), CppProfile.Cpp20, new CppEmitOptions { Namespace = given })[0].Content;
    return Regex.Match(header, "^namespace (?<name>.*) \\{$", RegexOptions.Multiline).Groups["name"].Value;
  }

  private static IrModule Module(string name) => new(name, [Function("Run", IrType.I32, [], new IrReturn(I(42)))]);

  [TestCase("random", "random_", TestName = "Namespace_FunctionOfPosix_GetsASuffix")]
  [TestCase("Random", "random_", TestName = "Namespace_FunctionInUpperCase_GetsASuffix")]
  [TestCase("div", "div_", TestName = "Namespace_FunctionOfIsoC_GetsASuffix")]
  [TestCase("time_t", "time_t_", TestName = "Namespace_Type_GetsASuffix")]
  [TestCase("tm", "tm_", TestName = "Namespace_Structure_GetsASuffix")]
  [TestCase("environ", "environ_", TestName = "Namespace_Object_GetsASuffix")]
  [TestCase("preorder", "preorder_", TestName = "Namespace_Enumerator_GetsASuffix")]
  [TestCase("gamma", "gamma_", TestName = "Namespace_NameOfGnu_GetsASuffix")]
  [TestCase("sinf32", "sinf32_", TestName = "Namespace_VariantForAnInterchangeType_GetsASuffix")]
  [TestCase("lgammaf64_r", "lgammaf64_r_", TestName = "Namespace_ReentrantVariant_GetsASuffix")]
  [TestCase("errno", "errno_", TestName = "Namespace_Macro_GetsASuffix")]
  [TestCase("si_pid", "si_pid_", TestName = "Namespace_MacroForAMember_GetsASuffix")]
  [TestCase("my.errno", "my::errno_", TestName = "Namespace_MacroInALaterSegment_GetsASuffix")]
  [TestCase("time.div", "time_::div", TestName = "Namespace_LaterSegment_Stays")]
  [TestCase("randoms", "randoms", TestName = "Namespace_OneLetterMore_Stays")]
  [TestCase("rando", "rando", TestName = "Namespace_OneLetterLess_Stays")]
  [TestCase("foof32", "foof32", TestName = "Namespace_VariantOfNoFunction_Stays")]
  [TestCase("next_r", "next_r", TestName = "Namespace_ReentrantOfNoFunction_Stays")]
  public void Namespace_OfAModule(string module, string expected) => Assert.That(NamespaceOf(module), Is.EqualTo(expected));

  [Test]
  public void Namespace_Given_IsNotChanged() => Assert.That(NamespaceOf("random", "index"), Is.EqualTo("index"));

  [Test, Category("Slow")]
  public void Module_NamedAsAFunctionOfTheLibrary_CompilesAndRuns() {
    var driver = """
      #include <cstdlib>
      #include <iostream>
      #include "random.hpp"

      int main() {
        std::cout << random_::run();
      }
      """;
    CompileAndRunAllStandards(Module("random"), driver, output => Assert.That(output.Trim(), Is.EqualTo("42")));
  }

  /// <summary>The list has no gap: g++ takes a namespace for every word its own headers use, all of them in one file.</summary>
  [Test, Category("Slow"), Platform("Linux")]
  public void Namespace_ForEveryWordOfTheStandardHeaders_Compiles() {
    if (!File.Exists("/usr/bin/g++"))
      Assert.Ignore("No g++ on this runner.");

    var folder = Directory.CreateTempSubdirectory("polypiler-cpp-library-names-").FullName;
    try {
      var runner = new ProcessRunner();
      var source = Path.Combine(folder, "all.cpp");
      File.WriteAllText(source, "#include <bits/stdc++.h>\n");
      var headers = runner.Run(["/usr/bin/g++", "-std=c++20", "-E", "-P", source], TimeSpan.FromMinutes(1));
      Assert.That(headers.ExitCode, Is.Zero, headers.StandardError);

      var words = Regex.Matches(headers.StandardOutput, @"\b[a-z][a-z0-9_]*\b").Select(match => match.Value).Concat(["errno", "si_pid"]);
      var names = new SortedSet<string>(words.Select(word => CppNaming.Namespace(word, null)), StringComparer.Ordinal);
      Assert.That(names, Does.Contain("random_").And.Contain("vector").And.Contain("errno_"));

      File.AppendAllLines(source, names.Select(name => $"namespace {name} {{ int run(); }}"));
      var built = runner.Run(["/usr/bin/g++", "-std=c++20", "-fsyntax-only", source], TimeSpan.FromMinutes(1));
      Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    } finally {
      Directory.Delete(folder, true);
    }
  }

}
