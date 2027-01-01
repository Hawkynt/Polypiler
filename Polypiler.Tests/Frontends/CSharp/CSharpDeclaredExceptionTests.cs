using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>System.IO.InvalidDataException</c> (#2913) and <c>EndOfStreamException</c> (#3934), which the module declares as classes of its own: what
/// the imported module computes against the C# compiler's build of the same source, the class and its
/// constructors, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpDeclaredExceptionTests {

  private const string Header = "#nullable disable\nusing System;\nusing System.IO;\n";
  private const string Name = "InvalidDataException";

  private static string Snippet(string members, string types = "") => $"{Header}{types} public static class Snippet {{ {members} }}";

  private static IrModule Imported(string source) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  private static IrModule AgreesWithDotNet(string source, params object[][] calls) {
    var module = Imported(source);
    foreach (var arguments in calls.Length == 0 ? [[]] : calls) {
      var call = new PrototypeCall("F", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(GeneratedCSharp.Compile(source, false).Outcome(call)), call.ToString());
    }

    return module;
  }

  private static IrClassType Declared(IrModule module) => module.Types.OfType<IrClassType>().Single(type => type.Name == Name);

  private static Diagnostic[] Refusals(string source) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Null);
    return [.. result.Diagnostics];
  }

  /// <summary>Test design 1: every constructor, by its name and by the type expected, in a statement and in an expression.</summary>
  [TestCase("new InvalidDataException()"), TestCase("new InvalidDataException(\"bad token\")"), TestCase("new InvalidDataException(\"outer\", new FormatException(\"inner\"))")]
  [TestCase("Made()", "new()"), TestCase("Made()", "new(\"text\")")]
  public void Constructors_GiveTheMessageOfDotNet(string thrown, string made = "null") => AgreesWithDotNet(Snippet($$"""
    static InvalidDataException Made() { InvalidDataException e = {{made}}; return e; }
    public static string F(int k) {
      try { if (k == 0) throw {{thrown}}; return k > 1 ? "none" : throw {{thrown}}; }
      catch (InvalidDataException e) { return e.InnerException == null ? e.Message : e.Message + "/" + e.InnerException.Message; }
    }
    """), [0], [1], [2]);

  /// <summary>Test design 2: the clause .NET selects, whatever clauses stand around it.</summary>
  [TestCase("catch (InvalidDataException) { return 1; } catch (Exception) { return 2; }")]
  [TestCase("catch (InvalidOperationException) { return 1; } catch (InvalidDataException) { return 2; } catch (ArgumentException) { return 3; }")]
  [TestCase("catch (InvalidDataException e) when (e.Message == \"b\") { return 1; } catch (InvalidDataException) { return 2; } catch { return 3; }")]
  [TestCase("catch (Exception e) { return e is InvalidDataException ? 1 : e is not InvalidOperationException ? 2 : 3; }")]
  [TestCase("catch (Exception e) { var d = e as InvalidDataException; return d == null ? 1 : d.Message.Length + 1; }")]
  [TestCase("catch (Exception e) { return ((InvalidDataException)e).Message.Length; }", false)]
  public void Handlers_AreSelectedAsInDotNet(string handlers, bool everyException = true) {
    var source = Snippet($$"""
      public static int F(int k) {
        try {
          if (k == 0) throw new InvalidDataException("a");
          if (k == 1) throw new InvalidDataException("b");
          if (k == 2) throw new InvalidOperationException("c");
          if (k == 3) throw new ArgumentException("d");
          return 0;
        } {{handlers}}
      }
      """);
    AgreesWithDotNet(source, everyException ? [[0], [1], [2], [3], [4]] : [[0], [1], [4]]);
  }

  /// <summary><c>EndOfStreamException</c> (#3934): its constructors and messages, the clause .NET selects, beside the other declared class.</summary>
  [TestCase("throw new EndOfStreamException();")]
  [TestCase("throw new EndOfStreamException(\"cut\");")]
  [TestCase("throw new EndOfStreamException(\"cut\", new FormatException(\"inner\"));")]
  [TestCase("if (k == 0) throw new InvalidDataException(\"bad\"); if (k == 1) throw new EndOfStreamException(\"cut\"); throw new FormatException(\"other\");")]
  [TestCase("return \"none\";")]
  public void EndOfStream_IsDeclaredToo(string body) => AgreesWithDotNet(Snippet($$"""
    static string G(int k) { {{body}} }
    public static string F(int k) {
      try { return G(k); }
      catch (InvalidDataException e) { return "data " + e.Message; }
      catch (EndOfStreamException e) { return e.InnerException == null ? e.Message : e.Message + "/" + e.InnerException.Message; }
      catch (Exception e) { return e.Message + (e is EndOfStreamException ? 1 : 2); }
    }
    """), [0], [1], [2]);

  /// <summary>Test design 3: the constructors the source calls, or the one without parameters.</summary>
  [TestCase("try { return 1; } catch (InvalidDataException) { return 2; }", 1, 0)]
  [TestCase("throw new InvalidDataException(\"a\");", 1, 1)]
  [TestCase("if (k > 0) throw new InvalidDataException(\"a\"); throw new InvalidDataException(\"b\");", 1, 1)]
  [TestCase("if (k > 0) throw new InvalidDataException(\"a\", null); if (k < 0) throw new InvalidDataException(\"a\"); throw new InvalidDataException();", 3, 0)]
  public void Class_HasTheConstructorsTheSourceCalls(string body, int count, int fewest) {
    var module = Imported(Snippet($"public static int F(int k) {{ {body} }}"));
    var type = Declared(module);
    Assert.That(type.Constructors, Has.Count.EqualTo(count));
    Assert.That(module.Functions.Single(function => function.Name == type.Constructors[0].Function).Parameters, Has.Count.EqualTo(fewest + 1), "the receiver and the parameters");
    Assert.That((type.Base, type.IsSealed, type.Visibility), Is.EqualTo((IrExceptionClass.Exception, true, IrVisibility.Public)));
    Assert.That(module.Caveats, Is.EqualTo(new[] { CSharpFrontend.ExceptionClass }));
  }

  /// <summary>Test design 4: wherever the source names the class first, the module has it once.</summary>
  [TestCase("public static int F() => G(1); static int G(int k) { if (k > 1) throw new InvalidDataException(\"a\"); return k; }", "", TestName = "two methods")]
  [TestCase("static InvalidDataException E; public static int F() { E = new InvalidDataException(\"abc\"); return E.Message.Length; }", "", TestName = "static field")]
  [TestCase("public static int F() { var d = new D(); d.Keep(new InvalidDataException(\"abc\")); return d.E.Message.Length; }",
    "public sealed class D { public InvalidDataException E; public void Keep(InvalidDataException e) { E = e; } }", TestName = "field of a class")]
  [TestCase("public static int F() { try { return new D().M(); } catch (Exception e) { return e.Message.Length; } }",
    "public sealed class D { public int M() { throw new InvalidDataException(\"abc\"); } }", TestName = "body of a class")]
  [TestCase("static T G<T>(T a, int k) { if (k > 1) throw new InvalidDataException(\"abc\"); return a; } public static int F() { try { return G(1, 1) + G(2L, 2) > 0 ? 1 : 2; } catch (InvalidDataException) { return 3; } }",
    "", TestName = "generic method")]
  [TestCase("static T G<T>(T a) { throw new InvalidDataException(\"abc\"); } public static int F() { try { return G(1); } catch (Exception e) { return e.Message.Length; } }", "", TestName = "generic method alone")]
  [TestCase("public static int F() { try { var b = new Box<int>(); return b.Take(); } catch (Exception e) { return e.Message.Length; } }",
    "public sealed class Box<T> { public T V; public T Take() { throw new InvalidDataException(\"abc\"); } }", TestName = "generic class")]
  public void Class_IsDeclaredOnce(string members, string types) => Assert.That(Declared(AgreesWithDotNet(Snippet(members, types))).Constructors, Has.Count.EqualTo(1));

  /// <summary>Test design 4: a type first named as one that may be null is the same class.</summary>
  [Test]
  public void Class_IsTheSameWhereNullIsAllowed() {
    var module = AgreesWithDotNet("#nullable enable\nusing System.IO;\n" + """
      public static class Snippet {
        static InvalidDataException? Check(int k) => k > 0 ? new InvalidDataException("abc") : null;
        public static int F(int k) { var e = Check(k); try { if (e != null) throw e; return 0; } catch (InvalidDataException) { return 1; } }
      }
      """, [0], [1]);
    Assert.That(Declared(module).Constructors, Has.Count.EqualTo(1));
  }

  /// <summary>Test design 4: two files of the static class share the class, with the constructors either calls.</summary>
  [Test]
  public void Class_IsSharedByTheFilesOfAModule() {
    var result = CSharpFrontend.Import([
      new CSharpSource("A.cs", Header + "public static partial class Snippet { public static int A(int k) { if (k > 0) throw new InvalidDataException(\"a\"); return k; } }"),
      new CSharpSource("B.cs", Header + "public static partial class Snippet { public static int B(int k) { if (k > 0) throw new InvalidDataException(); return A(k); } }")
    ], false, []);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(Declared(result.Module!).Constructors, Has.Count.EqualTo(2));
  }

  /// <summary>Test design 5: a class of the source that has the name is its own class, and beside the one of .NET a second type of the name.</summary>
  [Test]
  public void OwnClassOfTheName_IsNotTheOneOfDotNet() {
    const string Own = "public sealed class InvalidDataException : Exception { public InvalidDataException() : base(\"own\") { } }";
    Assert.That(AgreesWithDotNet(Snippet("public static string F() { try { throw new InvalidDataException(); } catch (InvalidDataException e) { return e.Message; } }", Own)).Caveats, Is.Empty);
    var both = Refusals(Snippet("public static int F(int k) { if (k > 0) throw new InvalidDataException(); throw new System.IO.InvalidDataException(); }", Own));
    Assert.That(both.Select(refusal => refusal.Code).Distinct(), Is.EqualTo(new[] { CSharpFrontend.Unsupported }));
    Assert.That(both[0].Message, Does.Contain("a second type named InvalidDataException"));
  }

  /// <summary>Test design 6: C# of the oldest and the newest profile compiles, and every JavaScript level takes the module.</summary>
  [Test]
  public void Targets_WriteTheClass() {
    var module = Imported(Snippet("public static int F(byte[] d) { try { if (d.Length < 2) throw new InvalidDataException(\"cut\"); return d[0]; } catch (InvalidDataException) { return -1; } }"));
    foreach (var profile in new[] { CSharpProfile.Parse("net2.0"), CSharpProfile.Default }) {
      Assert.That(LegalizedCSharp.Check(module, profile), Is.Empty, profile.Name);
      var text = LegalizedCSharp.Emit(module, profile)[0].Content;
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
      Assert.That(text, Does.Contain("sealed class InvalidDataException : global::System.Exception").And.Contain("Caveats of the import: cs-exception-class."));
    }

    foreach (var level in JavaScriptProfile.LevelNames)
      Assert.That(LegalizedJavaScript.Check(module, JavaScriptProfile.Parse(level, level == "es5" ? "cjs" : "esm")), Is.Empty, level);
  }

  /// <summary>Test design 7: the classes a host operation throws, the .NET base class, other members and an object initializer.</summary>
  [TestCase("throw new IOException();", "the library exception class IOException")]
  [TestCase("try { } catch (FileNotFoundException) { }", "the library exception class FileNotFoundException")]
  [TestCase("try { } catch (SystemException) { }", "the library exception class SystemException")]
  [TestCase("try { } catch (InvalidDataException e) { var s = e.StackTrace; }", "Exception.StackTrace")]
  [TestCase("throw new InvalidDataException(\"a\") { Source = \"b\" };", "an object initializer")]
  public void Others_AreRefusedByName(string body, string what) {
    var refusal = Refusals(Snippet($"public static void F() {{ {body} }}"))[0];
    Assert.That(refusal.Code, Is.EqualTo(CSharpFrontend.Unsupported));
    Assert.That(refusal.Message, Does.Contain(what));
  }

}
