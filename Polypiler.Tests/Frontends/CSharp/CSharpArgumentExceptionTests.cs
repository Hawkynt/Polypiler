using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// The constructors of the argument exceptions that name a parameter (#3039): the message the imported
/// module gives against the C# compiler's build of the same source, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpArgumentExceptionTests {

  private const string Types = "public enum Kind : byte { None, Fast = 3 } ";

  private static string Snippet(string members, string types = "") => $"#nullable disable\nusing System;\n{Types}{types} public static class Snippet {{ {members} }}";

  /// <summary>Holds the message of what <c>F</c> throws against the C# compiler's build; .NET breaks the line as the platform does.</summary>
  private static IrModule AgreesWithDotNet(string members, string types, params object[][] calls) {
    var source = Snippet($$"""{{members}} public static string Guarded(int k) { try { return "" + F(k); } catch (Exception e) { return e.Message; } }""", types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("Guarded", arguments);
      Assert.That(Unix(PrototypeFixture.InterpretedOutcome(module, call)), Is.EqualTo(Unix(built.Outcome(call))), call.ToString());
    }

    return module;
  }

  private static string Unix(object outcome) => $"{outcome}".Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\\r\\n", "\\n", StringComparison.Ordinal);

  private static IrModule Throws(string exception, string prefix = "") => AgreesWithDotNet($"public static int F(int k) {{ {prefix} throw new {exception}; }}", "", [0], [-5]);

  /// <summary>Test design 1: each constructor, with a constant and a computed message.</summary>
  [TestCase("ArgumentException(\"Bad.\", nameof(k))"), TestCase("ArgumentException($\"Bad {k}.\", nameof(k))"), TestCase("ArgumentException(\"Bad \" + k, \"k\")")]
  [TestCase("ArgumentException(\"Bad.\", nameof(k), new Exception(\"inner\"))"), TestCase("ArgumentException(k < 0 ? \"low\" : \"high\", nameof(k))")]
  [TestCase("ArgumentOutOfRangeException(nameof(k))"), TestCase("ArgumentOutOfRangeException(nameof(k), \"Bad.\")"), TestCase("ArgumentOutOfRangeException(nameof(k), $\"Bad {k}.\")")]
  [TestCase("ArgumentOutOfRangeException(nameof(k), k, \"Bad.\")"), TestCase("ArgumentOutOfRangeException(nameof(k), k, $\"Bad {k + 1}.\")"), TestCase("ArgumentOutOfRangeException(\"k\", k * 2, \"Bad.\")")]
  [TestCase("ArgumentNullException(nameof(k), \"Bad.\")"), TestCase("ArgumentNullException(nameof(k), $\"Bad {k}.\")")]
  public void Message_IsTheOneOfDotNet(string exception) => Throws(exception);

  /// <summary>Test design 2: a parameter name and a message that are null or empty.</summary>
  [TestCase("ArgumentException(\"Bad.\", (string)null)"), TestCase("ArgumentException(\"Bad.\", \"\")"), TestCase("ArgumentException(null, nameof(k))"), TestCase("ArgumentException(\"\", nameof(k))")]
  [TestCase("ArgumentOutOfRangeException((string)null)"), TestCase("ArgumentOutOfRangeException(\"\")"), TestCase("ArgumentOutOfRangeException(null, \"Bad.\")")]
  [TestCase("ArgumentOutOfRangeException(nameof(k), (string)null)"), TestCase("ArgumentOutOfRangeException(null, k, null)"), TestCase("ArgumentOutOfRangeException(\"\", k, \"\")")]
  [TestCase("ArgumentNullException(nameof(k), (string)null)"), TestCase("ArgumentNullException(null, \"Bad.\")")]
  public void Nothing_ReadsAsInDotNet(string exception) => Throws(exception);

  /// <summary>Test design 3: the value the argument had, of each type that has a text.</summary>
  [TestCase("(byte)255"), TestCase("(sbyte)-128"), TestCase("short.MinValue"), TestCase("ushort.MaxValue"), TestCase("int.MinValue"), TestCase("uint.MaxValue"), TestCase("long.MinValue"), TestCase("ulong.MaxValue")]
  [TestCase("(byte)k"), TestCase("(long)k << 40"), TestCase("(ulong)k"), TestCase("'x'"), TestCase("(char)(k + 70)"), TestCase("true"), TestCase("k < 0"), TestCase("\"text\""), TestCase("\"\"")]
  [TestCase("Kind.Fast"), TestCase("(Kind)(k + 8)"), TestCase("null"), TestCase("(object)k"), TestCase("((object)(k))")]
  public void ActualValue_IsWrittenAsInDotNet(string value) => Throws($"ArgumentOutOfRangeException(nameof(k), {value}, \"Bad.\")");

  /// <summary>Test design 4: named arguments, and arguments with effects in the order they are written.</summary>
  [TestCase("ArgumentException(paramName: \"k\", message: \"Bad.\")"), TestCase("ArgumentException(message: $\"Bad {k++}.\", paramName: \"k\")")]
  [TestCase("ArgumentOutOfRangeException(message: \"Bad.\", actualValue: k++, paramName: \"k\")"), TestCase("ArgumentOutOfRangeException(message: $\"Bad {k++}.\", actualValue: k++, paramName: \"k\")")]
  [TestCase("ArgumentOutOfRangeException(\"k\", k++, \"Bad.\")"), TestCase("ArgumentOutOfRangeException(\"k\", 7, $\"Bad {k++}.\")")]
  [TestCase("ArgumentException(innerException: new Exception(\"i\"), message: \"Bad.\", paramName: \"k\")"), TestCase("InvalidOperationException(innerException: new Exception(\"i\"), message: \"Bad.\")")]
  public void Arguments_RunInTheOrderWritten(string exception) => Throws(exception);

  /// <summary>Test design 5: the places a new exception stands in.</summary>
  [TestCase("public static int F(int k) => k > 0 ? k : throw new ArgumentOutOfRangeException(nameof(k), k, \"Bad.\");", "")]
  [TestCase("public static int F(int k) { var e = new ArgumentException(\"Bad.\", nameof(k)); if (k > 0) return k; throw e; }", "")]
  [TestCase("static Exception Made(int k) => new ArgumentOutOfRangeException(nameof(k)); public static int F(int k) => throw Made(k);", "")]
  [TestCase("public static int F(int k) => throw new Bad(k);", "public sealed class Bad : ArgumentException { public Bad(int level) : base($\"Level {level}.\", nameof(level)) { } }")]
  [TestCase("public static int F(int k) => throw new Bad(k);", "public sealed class Bad : ArgumentOutOfRangeException { public Bad(int level) : base(nameof(level), level, \"Bad.\") { } }")]
  [TestCase("public static int F(int k) => throw new Bad(k);", "public sealed class Bad : ArgumentException { public Bad(int level) : base(null, nameof(level)) { } }")]
  [TestCase("public static int F(int k) => throw new Bad(k);", "public sealed class Bad : ArgumentOutOfRangeException { public Bad(int level) : base(nameof(level), (string)null) { } }")]
  [TestCase("public static int F(int k) => throw new Bad(k);", "public sealed class Bad : ArgumentException { public Bad(int level) : base(\"b\") { } }")]
  public void Exception_StandsWhereAnyDoes(string members, string types) => AgreesWithDotNet(members, types, [0], [1]);

  /// <summary>Test design 6: the clause .NET selects, and the inner exception.</summary>
  [TestCase("ArgumentException(\"Bad.\", nameof(k), new InvalidOperationException(\"inner\"))"), TestCase("ArgumentOutOfRangeException(nameof(k), k, \"Bad.\")")]
  [TestCase("ArgumentOutOfRangeException(nameof(k))"), TestCase("ArgumentNullException(nameof(k), \"Bad.\")")]
  public void Exception_IsCaughtAsInDotNet(string exception)
    => AgreesWithDotNet($"public static string F(int k) {{ try {{ throw new {exception}; }} catch (ArgumentOutOfRangeException e) {{ return \"range \" + e.Message; }} catch (ArgumentException e) {{ return \"argument \" + (e.InnerException == null ? \"none\" : e.InnerException.Message); }} }}", "", [[0]]);

  /// <summary>Test design 7: a constant text is one constant.</summary>
  [TestCase("ArgumentException(\"Bad.\", nameof(k))", "Bad. (Parameter 'k')")]
  [TestCase("ArgumentOutOfRangeException(nameof(k), \"x\", \"Bad.\")", "Bad. (Parameter 'k')\nActual value was x.")]
  public void ConstantMessage_IsOneConstant(string exception, string expected) {
    var thrown = Throws(exception).Functions.Single(function => function.Name == "F").Body.Statements.OfType<IrThrow>().Single();
    Assert.That(((IrNew)thrown.Exception).Arguments, Is.EqualTo(new IrExpr[] { new IrStrConst(expected) }));
  }

  /// <summary>Test design 7: the C# written back says the same; <c>ArgumentOutOfRangeException</c> does not yet (#3040).</summary>
  [TestCase("ArgumentException(\"Bad.\", nameof(k))"), TestCase("ArgumentException($\"Bad {k}.\", nameof(k))"), TestCase("ArgumentNullException(nameof(k), \"Bad.\")")]
  public void WrittenBack_SaysTheSame(string exception) {
    var source = Snippet($"public static int F(int k) => throw new {exception}; public static string Guarded(int k) {{ try {{ return \"\" + F(k); }} catch (ArgumentException e) {{ return e.Message; }} }}");
    var text = LegalizedCSharp.Emit(PrototypeFixture.Import("Snippet.cs", source), CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("Guarded", [3]);
    Assert.That(Unix(GeneratedCSharp.Compile(text, false).Outcome(call)), Is.EqualTo(Unix(GeneratedCSharp.Compile(source, false).Outcome(call))), text);
  }

  /// <summary>Test design 8: what has no form is refused by name.</summary>
  [TestCase("throw new ArgumentException(\"Bad.\", name);", "a parameter name that is no constant")]
  [TestCase("throw new ArgumentOutOfRangeException(name);", "a parameter name that is no constant")]
  [TestCase("throw new ArgumentOutOfRangeException(\"k\", new object(), \"Bad.\");", "string + object")]
  [TestCase("int? n = k; throw new ArgumentOutOfRangeException(\"k\", n, \"Bad.\");", "string + int?")]
  [TestCase("throw new ArgumentOutOfRangeException(\"k\", k++, $\"Bad {k}.\");", "a message of an exception that is computed after another argument")]
  [TestCase("throw new ArgumentException(innerException: Made(), message: $\"Bad {k}.\", paramName: \"k\");", "a message of an exception that is computed after another argument")]
  [TestCase("throw new ArgumentException(\"Bad.\", \"k\") { Source = \"x\" };", "an object initializer of an exception")]
  [TestCase("try { } catch (ArgumentException e) { throw new Exception(e.ParamName); }", "ArgumentException.ParamName")]
  [TestCase("throw new ArgumentException(Maybe(k), \"k\");", "a message of an exception that may be null")]
  public void OtherForms_AreRefusedByName(string body, string named) => Refuses(Snippet($"static Exception Made() => new Exception();\n#nullable enable\nstatic string? Maybe(int k) => \"a\";\npublic static void F(int k, string name) {{ {body} }}"), named);

  private static void Refuses(string source, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named)), string.Join("; ", result.Diagnostics));
  }

}
