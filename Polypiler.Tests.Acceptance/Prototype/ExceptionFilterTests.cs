using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Acceptance.Prototype;

/// <summary>
/// The filter of a catch clause below the first one that has a variable (#3230): node runs the translation at every
/// level as .NET runs the source, whatever the clauses name their variables.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("core")]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase), Parallelizable(ParallelScope.All)]
public sealed class ExceptionFilterTests {

  private const string Source = """
    using System;
    public static class Later {
      static void Throw(int k) {
        if (k == 0) throw new FormatException("a");
        if (k == 1) throw new InvalidOperationException("b");
        if (k == 2) throw new InvalidOperationException("other");
        if (k == 3) throw new OverflowException("integer overflow");
      }
      public static string Names(int k) {
        try { Throw(k); return "none"; }
        catch (FormatException first) when (first.Message == "a") { return "1" + first.Message; }
        catch (InvalidOperationException second) when (second.Message == "b") { return "2" + second.Message; }
        catch (Exception third) when (third.Message == "other") { return "3" + third.Message; }
      }
      public static string Unnamed(int k) {
        try { Throw(k); return "none"; }
        catch (FormatException) { return "1"; }
        catch (InvalidOperationException e) when (e.Message == "b") { return "2" + e.Message; }
        catch (InvalidOperationException) { return "3"; }
      }
      public static string SameName(int k) {
        try { Throw(k); return "none"; }
        catch (FormatException e) when (e.Message == "a") { return "1" + e.Message; }
        catch (InvalidOperationException e) when (e.Message == "b") { return "2" + e.Message; }
        catch (Exception e) { return "3" + e.Message; }
      }
      static void Replaces(int k) {
        try { Throw(k); }
        catch (FormatException first) when (first.Message == "a") { first = null; throw; }
        catch (InvalidOperationException second) when (second.Message == "b") { second = null; throw; }
      }
      public static string Rethrown(int k) {
        try { Replaces(k); return "none"; }
        catch (FormatException e) { return "F" + e.Message; }
        catch (InvalidOperationException e) { return "I" + e.Message; }
        catch (OverflowException e) { return "O" + e.Message; }
      }
      public static string Nested(int k) {
        try { Throw(k); return "none"; }
        catch (FormatException e) { return e.Message; }
        catch (InvalidOperationException e) when (e.Message == "b") {
          try { Throw(3); return "none"; }
          catch (FormatException f) { return f.Message; }
          catch (OverflowException f) when (f.Message == "integer overflow") { return e.Message + f.Message; }
        }
        catch (Exception e) { return "last " + e.Message; }
      }
    }
    """;

  private static IEnumerable<string> Levels => JavaScriptProfile.LevelNames;

  [TestCaseSource(nameof(Levels))]
  public void EveryClause_ReadsItsOwnVariable_AsInDotNet(string level) {
    var profile = JavaScriptProfile.Parse(level, level == "es5" ? "cjs" : "esm");
    var calls = new[] { "Names", "Unnamed", "SameName", "Rethrown", "Nested" }.SelectMany(method => Enumerable.Range(0, 5).Select(k => new PrototypeCall(method, [k]))).ToList();
    var original = GeneratedCSharp.Compile(Source, false);
    var text = LegalizedJavaScript.Emit(CSharpFrontend.Import("Later.cs", Source).Module!, profile).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);

    var directory = Directory.CreateTempSubdirectory("polypiler-");
    try {
      File.WriteAllText(Path.Combine(directory.FullName, "Later" + profile.Extension), text);
      var outcomes = Toolchain.NodeOutcomes(directory.FullName, "Later" + profile.Extension, calls, true);
      Assert.That(calls.Zip(outcomes, (call, outcome) => $"{call} {outcome}"), Is.EqualTo(calls.Select(call => $"{call} {original.Outcome(call)}")), text);
    } finally {
      directory.Delete(true);
    }
  }

}
