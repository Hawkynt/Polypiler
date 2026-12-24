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
/// <c>ArgumentNullException.ThrowIfNull</c> and the throws of the class (#2957): what the imported module
/// computes, .NET's message included, against the C# compiler's build of the same source, the class the
/// module declares, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpNullGuardTests {

  private const string Header = "#nullable disable\nusing System;\nusing System.Collections.Generic;\n";
  private const string Name = "ArgumentNullException";

  private static string Snippet(string members, string types = "") => $"{Header}{types} public static class Snippet {{ {members} }}";

  /// <summary>
  /// Holds <c>Guarded</c>, which gives the message of the <c>ArgumentException</c> that <c>F</c> throws,
  /// against the C# compiler's build; any other exception is compared as the trap it is.
  /// </summary>
  private static IrModule AgreesWithDotNet(string members, string types, params object[][] calls) {
    var source = Snippet($$"""{{members}} public static string Guarded(int k) { try { return "" + F(k); } catch (ArgumentException e) { return e.Message; } }""", types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("Guarded", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static IrClassType[] Declared(IrModule module) => [.. module.Types.OfType<IrClassType>().Where(type => type.Name == Name)];

  private static IrBlock Body(IrModule module) => module.Functions.Single(function => function.Name == "F").Body;

  private const string Node = "public sealed class Node { public int V; }";

  /// <summary>Test design 1: null and a value of every kind of reference, and a nullable value.</summary>
  [TestCase("byte[]", "new byte[2]"), TestCase("string[]", "new string[] { \"a\" }"), TestCase("Node", "new Node()")]
  [TestCase("Func<int, int>", "x => x + 1"), TestCase("int?", "5"), TestCase("Exception", "new Exception()")]
  public void Guard_ThrowsForNull(string type, string value) {
    var module = AgreesWithDotNet($"static int G({type} data) {{ ArgumentNullException.ThrowIfNull(data); return 7; }} public static int F(int k) {{ {type} v = null; if (k > 0) v = {value}; return G(v); }}", Node, [0], [1]);
    Assert.That(Declared(module), Has.Length.EqualTo(1));
  }

  /// <summary>Test design 1: a string and a list, whose null only a caller of the module has: the check itself.</summary>
  [TestCase("string"), TestCase("List<int>")]
  public void Guard_TestsWhatACallerPasses(string type) {
    var module = PrototypeFixture.Import("Snippet.cs", Snippet($"public static int F({type} data) {{ ArgumentNullException.ThrowIfNull(data); return 7; }}"));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Body(module).Statements[0], Is.InstanceOf<IrIf>().With.Property("Condition").InstanceOf<IrIsNull>());
  }

  /// <summary>Test design 1: a string that is there passes.</summary>
  [Test]
  public void Guard_PassesAString() => AgreesWithDotNet("static int G(string text) { ArgumentNullException.ThrowIfNull(text); return text.Length; } public static int F(int k) => G(\"abc\") + k;", "", [[1]]);

  /// <summary>Test design 1: a row of an array of arrays, whose text names the parameter.</summary>
  [Test]
  public void Guard_NamesTheTextOfItsArgument()
    => AgreesWithDotNet("public static int F(int k) { var rows = new List<byte[]>(); rows.Add(null); rows.Add(new byte[1]); ArgumentNullException.ThrowIfNull( rows [ k ] ); return 7; }", "", [0], [1]);

  /// <summary>Test design 2: a value that is never null leaves nothing of the guard.</summary>
  [TestCase("int", "k"), TestCase("bool", "k > 0"), TestCase("P", "new P(k)")]
  public void Guard_OfAValueType_LeavesNothing(string type, string value) {
    var module = AgreesWithDotNet($"public static int F(int k) {{ {type} v = {value}; ArgumentNullException.ThrowIfNull(v); return 7; }}", "public readonly struct P { public readonly int X; public P(int x) { X = x; } }", [0], [1]);
    Assert.That(Body(module).Statements, Has.None.InstanceOf<IrIf>());
    Assert.That(Declared(module), Is.Empty);
    Assert.That(module.Caveats, Has.No.Member(CSharpFrontend.ExceptionClass));
  }

  /// <summary>Test design 2: a table of the module is never null.</summary>
  [Test]
  public void Guard_OfATable_LeavesNothing()
    => Assert.That(Declared(AgreesWithDotNet("static readonly byte[] Table = { 1, 2 }; public static int F(int k) { ArgumentNullException.ThrowIfNull(Table); return Table[k]; }", "", [0], [1])), Is.Empty);

  /// <summary>Test design 2: a type parameter is the type it stands for.</summary>
  [Test]
  public void Guard_OfATypeParameter_IsTheOneOfItsType()
    => AgreesWithDotNet("static int G<T>(T v) { ArgumentNullException.ThrowIfNull(v); return 7; } public static int F(int k) { byte[] none = null; return k > 0 ? G(k) : G(none); }", "", [0], [1]);

  /// <summary>Test design 3: every place a statement stands in.</summary>
  [TestCase("static void Check(byte[] d) => ArgumentNullException.ThrowIfNull(d); public static int F(int k) { Check(k > 0 ? new byte[1] : null); return 7; }", "")]
  [TestCase("public static int F(int k) { byte[] d = null; if (k > 0) d = new byte[1]; void Check() => ArgumentNullException.ThrowIfNull(d); Check(); return 7; }", "")]
  [TestCase("public static int F(int k) { Action<byte[]> check = d => ArgumentNullException.ThrowIfNull(d); check(k > 0 ? new byte[1] : null); return 7; }", "")]
  [TestCase("public static int F(int k) => new Reader(k > 0 ? new byte[3] : null).Size;", "public sealed class Reader { public readonly int Size; public Reader(byte[] data) { ArgumentNullException.ThrowIfNull(data); Size = data.Length; } }")]
  public void Guard_StandsWhereStatementsStand(string members, string types) => AgreesWithDotNet(members, types, [0], [1]);

  /// <summary>Test design 4: the value is evaluated once, also where it is never null.</summary>
  [TestCase("ArgumentNullException.ThrowIfNull(k++);")]
  [TestCase("ArgumentNullException.ThrowIfNull(8 / k);")]
  [TestCase("var rows = new List<byte[]>(); rows.Add(new byte[1]); rows.Add(new byte[1]); rows.Add(new byte[1]); ArgumentNullException.ThrowIfNull(rows[k++]);")]
  public void Value_IsEvaluatedOnce(string guard) => AgreesWithDotNet($"public static int F(int k) {{ {guard} return k; }}", "", [0], [1], [2]);

  /// <summary>Test design 5: the parameter name in .NET's message.</summary>
  [TestCase("d"), TestCase("((d))"), TestCase("d!"), TestCase("(d!)"), TestCase("d, \"other\""), TestCase("d, nameof(k)"), TestCase("d, null"), TestCase("d, \"\""), TestCase("argument: d, paramName: \"n\"")]
  public void Message_IsTheOneOfDotNet(string arguments) => AgreesWithDotNet($"public static int F(int k) {{ byte[] d = null; ArgumentNullException.ThrowIfNull({arguments}); return k; }}", "", [[0]]);

  /// <summary>Test design 6: the class thrown by name.</summary>
  [TestCase("byte[] d = null; if (k > 0) d = new byte[2]; var e = d ?? throw new ArgumentNullException(nameof(d)); return e.Length;")]
  [TestCase("if (k > 0) throw new ArgumentNullException(); return k;")]
  [TestCase("if (k > 0) throw new System.ArgumentNullException(\"k\"); return k;")]
  [TestCase("return k > 0 ? k : throw new ArgumentNullException((string)null);")]
  public void Throws_GiveTheMessageOfDotNet(string body) => AgreesWithDotNet($"public static int F(int k) {{ {body} }}", "", [0], [1]);

  /// <summary>Test design 7: the clause .NET selects.</summary>
  [TestCase("catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; }")]
  [TestCase("catch (NullReferenceException) { return 1; } catch (InvalidOperationException) { return 2; } catch (Exception) { return 3; }")]
  [TestCase("catch (Exception e) when (e is ArgumentException) { return 1; }")]
  public void Guard_IsCaughtAsInDotNet(string handlers)
    => AgreesWithDotNet($"public static int F(int k) {{ byte[] d = null; if (k > 0) d = new byte[1]; try {{ ArgumentNullException.ThrowIfNull(d); return 0; }} {handlers} }}", "", [0], [1]);

  /// <summary>Test design 8: however many throws and files, one class with one constructor and one caveat.</summary>
  [Test]
  public void Class_IsDeclaredOnce() {
    var result = CSharpFrontend.Import([
      new CSharpSource("A.cs", Header + "public static partial class Snippet { public static int A(byte[] d) { ArgumentNullException.ThrowIfNull(d); return d.Length; } }"),
      new CSharpSource("B.cs", Header + "public static partial class Snippet { public static int B(byte[] d, int[] e) { ArgumentNullException.ThrowIfNull(d); ArgumentNullException.ThrowIfNull(e); return d.Length; } }")
    ], false, []);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var type = Declared(result.Module!).Single();
    Assert.That((type.Base, type.IsSealed, type.Visibility, type.Constructors.Count), Is.EqualTo((IrExceptionClass.ArgumentException, true, IrVisibility.Public, 1)));
    Assert.That(result.Module!.Caveats, Is.EqualTo(new[] { CSharpFrontend.ExceptionClass }));
  }

  /// <summary>Test design 8: C# of the oldest and the newest profile compiles, and every JavaScript level takes the module.</summary>
  [Test]
  public void Targets_WriteTheGuard() {
    var module = PrototypeFixture.Import("Snippet.cs", Snippet("public static int F(byte[] d) { ArgumentNullException.ThrowIfNull(d); return d.Length; }"));
    foreach (var profile in new[] { CSharpProfile.Parse("net2.0"), CSharpProfile.Default }) {
      Assert.That(LegalizedCSharp.Check(module, profile), Is.Empty, profile.Name);
      var text = LegalizedCSharp.Emit(module, profile)[0].Content;
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
      Assert.That(text, Does.Contain("sealed class ArgumentNullException : global::System.ArgumentException"));
    }

    foreach (var level in JavaScriptProfile.LevelNames)
      Assert.That(LegalizedJavaScript.Check(module, JavaScriptProfile.Parse(level, level == "es5" ? "cjs" : "esm")), Is.Empty, level);
  }

  /// <summary>Test design 9: what the declared class cannot stand for, and the forms outside the subset, are refused by name.</summary>
  [TestCase("ArgumentNullException.ThrowIfNull(d, name);", "a parameter name that is no constant")]
  [TestCase("ArgumentNullException.ThrowIfNull(paramName: \"a\", argument: d);", "named arguments out of order")]
  [TestCase("for (var i = 0; i < 2; ArgumentNullException.ThrowIfNull(d)) ++i;", "a guard as the step of a for")]
  [TestCase("ArgumentNullException.ThrowIfNull(G);", "ArgumentNullException.ThrowIfNull on an expression without a type")]
  [TestCase("ArgumentNullException.ThrowIfNull(default(string));", "ArgumentNullException.ThrowIfNull on string")]
  [TestCase("unsafe { int* p = null; ArgumentNullException.ThrowIfNull(p); }", "ArgumentNullException.ThrowIfNull on int*")]
  [TestCase("ArgumentNullException.ThrowIfNull(new Dictionary<int, int>());", "ArgumentNullException.ThrowIfNull on ")]
  [TestCase("throw new ArgumentNullException(name);", "a parameter name that is no constant")]
  [TestCase("throw new ArgumentNullException(\"a\", \"b\");", "the constructor ArgumentNullException(paramName, message)")]
  [TestCase("throw new ArgumentNullException(\"a\", new Exception());", "the constructor ArgumentNullException(message, innerException)")]
  [TestCase("throw new ArgumentNullException(\"a\") { Source = \"b\" };", "an object initializer")]
  [TestCase("try { } catch (ArgumentNullException) { }", "the library exception class ArgumentNullException")]
  [TestCase("ArgumentNullException.ThrowIfNull(d); try { } catch (ArgumentNullException) { }", "the library exception class ArgumentNullException")]
  [TestCase("try { } catch (Exception e) { if (e is ArgumentNullException) return; }", "")]
  [TestCase("var e = new ArgumentNullException(\"a\"); throw e;", "ArgumentNullException")]
  public void OtherForms_AreRefusedByName(string body, string named) => Refuses(Snippet($"static void G() {{ }} public static void F(byte[] d, string name) {{ {body} }}"), named);

  /// <summary>Test design 9: a class of the source of that name, beside the one of .NET, and one derived from it.</summary>
  [TestCase("public sealed class ArgumentNullException : Exception { }", "System.ArgumentNullException.ThrowIfNull(d);", "a second type named ArgumentNullException")]
  [TestCase("public class Missing : ArgumentNullException { }", "throw new Missing();", "inheritance from ArgumentNullException")]
  public void Classes_AreRefusedByName(string types, string body, string named) => Refuses(Snippet($"public static void F(byte[] d) {{ {body} }}", types), named);

  private static void Refuses(string source, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named)), string.Join("; ", result.Diagnostics));
  }

}
