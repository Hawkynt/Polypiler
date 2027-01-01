using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.CSharp;

namespace Polypiler.Tests.Exceptions;

/// <summary>
/// The names the filters of a chain of catch clauses read in the generated JavaScript (#3230). That node then computes what .NET
/// does is held by <c>ExceptionFilterTests</c> of the acceptance tests.
/// </summary>
[TestFixture]
public sealed class JavaScriptCatchFilterTests {

  private static string Emitted(string clauses, string level) {
    var module = CSharpFrontend.Import("Later.cs", $$"""
      using System;
      public static class Later {
        public static int F(int k) {
          try {
            if (k == 0) throw new FormatException("a");
            throw new InvalidOperationException("b");
          } {{clauses}}
        }
      }
      """).Module!;
    return LegalizedJavaScript.Emit(module, JavaScriptProfile.Parse(level, "cjs")).Single().Content;
  }

  /// <summary>The filter of a clause whose variable is declared in its block reads the name the catch binds.</summary>
  [TestCase("es5", "var")]
  [TestCase("es2022", "let")]
  public void TheFilterOfALaterClause_ReadsTheBoundException(string level, string declaration) {
    var text = Emitted("""catch (FormatException first) when (first.Message == "a") { return 1; } catch (InvalidOperationException second) when (second.Message == "b") { return second.Message.Length; }""", level);
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("""first.message === "b" """.TrimEnd()));
      Assert.That(text, Does.Not.Contain("""second.message === "b" """.TrimEnd()));
      Assert.That(text, Does.Contain($"{declaration} second = first;"));
      Assert.That(text, Does.Contain("return second.message.length;"));
    });
  }

  /// <summary>A clause that gives its variable another value and throws on what it caught leaves the binding alone; without the throw it uses it.</summary>
  [TestCase("first = null; throw;", "throw $e;")]
  [TestCase("first = null; return first == null ? 1 : 2;", "catch (first)")]
  [TestCase("if (k > 5) throw; return first.Message.Length;", "throw first;")]
  public void AnAssignedVariable_IsNotWhatIsThrownOn(string body, string expected)
    => Assert.That(Emitted("catch (FormatException first) { " + body + " } catch (Exception) { return 3; }", "es2022"), Does.Contain(expected));

}
