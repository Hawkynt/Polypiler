using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Inner exceptions in Go (#4657): the method <c>Unwrap</c> of a class of the module, a <c>plyCausedError</c> around one
/// of the library, and neither where the module reads none. <c>be-go-inner-exceptions.feature</c> compares what the
/// packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class InnerExceptionTests {

  private const string Data = "public class Data : Exception { public int At; public Data(string m, Exception e) : base(m, e) { At = 2; } } ";

  private static IrModule Import(string members, string classes = "") => PrototypeFixture.Import("S.cs", $"using System; {classes} public static class S {{ {members} }}");

  private static string Text(string members, string classes = "") => Emit(Import(members, classes));

  [Test]
  public void AnInnerExceptionOfTheLibrary_IsUnwrapped() {
    var text = Text("public static void Make(Exception e) { throw new Exception(\"a\", e); } public static string Read(Exception e) => e.InnerException.Message;");
    Assert.That(text, Does.Contain("panic(&plyCausedError{error: errors.New(\"a\"), inner: e})")
      .And.Contain("type plyCausedError struct {\n\terror\n\tinner error\n}").And.Contain("func (e *plyCausedError) Unwrap() error {\n\treturn e.inner\n}")
      .And.Contain("plyNotNilError(errors.Unwrap(plyNotNilError(e))).Error()").Or.Contain("errors.Unwrap(plyNotNilError(e)).Error()"));
  }

  [Test]
  public void AnInnerExceptionOfTheModule_IsAField() => Assert.Multiple(() => {
    var text = Text("public static void Make(Data d) { throw new Data(\"a\", d); } public static bool Read(Data d) => d.InnerException == null;", Data);
    Assert.That(text, Does.Contain("type Data struct {\n\tmessage string\n\tinner   error\n\tAt      int32\n}").And.Contain("func (d *Data) Unwrap() error {\n\treturn d.inner\n}"));
    Assert.That(text, Does.Contain("return &Data{message: m, inner: e, At: 2}").And.Contain("return d.Unwrap() == nil"));
    Assert.That(text, Does.Not.Contain("plyCausedError"));
  });

  /// <summary>Go calls a method of this name with its own signature, so a method and a field of the source give way.</summary>
  [Test]
  public void AMemberNamedUnwrap_GivesWay() {
    var text = Text("public static bool Read(Named n) => n.InnerException == null && n.Unwrap() == 1 && n.inner == 2;", "public sealed class Named : Exception { public int inner; public int Unwrap() => 1; } ");
    Assert.That(text, Does.Contain("Unwrap() error {").And.Contain("Unwrap_() int32 {").And.Contain("return n.inner\n"));
  }

  [Test]
  public void AModuleThatReadsNone_KeepsNone() {
    var text = Text("public static void Make(Exception e) { throw new Data(\"a\", new Data(\"b\", null)); } public static void Two(Exception e) { throw new Exception(\"a\", e); }", Data.Replace(": base(m, e)", ": base(m)"));
    Assert.That(text, Does.Not.Contain("Unwrap").And.Not.Contain("inner").And.Not.Contain("plyCausedError"));
  }

  [TestCase("new Exception(\"a\")", TestName = "Go inner exception: none")]
  [TestCase("new Exception(\"a\", null)", TestName = "Go inner exception: null")]
  public void AnExceptionWithoutOne_IsPlain(string made)
    => Assert.That(Text($"public static void Make() {{ throw {made}; }} public static bool Read(Exception e) => e.InnerException == null;"), Does.Contain("panic(\"a\")").And.Not.Contain("plyCausedError"));

  /// <summary>One nobody reads is kept where making it could be observed.</summary>
  [TestCase("throw new Exception(\"a\", M());", "", "inner: M()", TestName = "Go inner exception: computed, in the library")]
  [TestCase("throw new Own();", "public sealed class Own : Exception { public Own() : base(\"a\", S.M()) { } } ", "inner:", TestName = "Go inner exception: computed, in the module")]
  public void AComputedOne_IsKept(string thrown, string classes, string kept)
    => Assert.That(Text($"static string _log = \"\"; public static string Log() => _log; public static Exception M() {{ _log += \"m\"; return new Exception(\"b\"); }} public static void Make() {{ {thrown} }}", classes), Does.Contain(kept));

  [Test]
  public void AChain_IsOneLiteralInTheOther()
    => Assert.That(Text("public static void Make(Exception e) { throw new Exception(\"a\", new Exception(\"b\", e)); } public static bool Read(Exception e) => e.InnerException == null;"), Does.Contain("inner: &plyCausedError{error: errors.New(\"b\"), inner: e}}"));

  /// <summary>As a value it is an error, whichever type holds it.</summary>
  [Test]
  public void AValueWithAnInnerException_IsAnError()
    => Assert.That(Text("public static Exception Make(Exception e, int k) { Exception made = new Exception(\"a\", e); if (k > 1) made = e; return made.InnerException; }"), Does.Contain("made := error(&plyCausedError{"));

  /// <summary>The class of an exception with an inner one is that of the error in it.</summary>
  [Test]
  public void ATestForAClass_LooksIntoTheError() {
    var text = Text("public static void Make(Exception e) { throw new FormatException(\"a\", e); } public static bool Read(Exception e) => e is FormatException && e.InnerException is ArgumentException;");
    Assert.That(text, Does.Contain("panic(&plyCausedError{error: plyFormatException(\"a\"), inner: e})").And.Contain("func plyIsFormatException(err error) bool {\n\tif e, ok := err.(*plyCausedError); ok {\n\t\terr = e.error\n\t}\n"));
  }

  /// <summary>An error of the host may wrap one of the system, which is no inner exception.</summary>
  [Test]
  public void AModuleWithTheHost_ReadsItsOwnAlone() {
    var text = Emit(GoInnerExceptionModules.Hosted(IrExceptionClass.Exception, IrExceptionClass.Constructor(IrExceptionClass.Exception, 2)));
    Assert.That(text, Does.Contain("plyInner(").And.Contain("\tcase *plyCausedError:\n\t\treturn errors.Unwrap(err)\n\t}\n\treturn nil\n"));
  }

  /// <summary>The classes of the module are among those the program makes; an abstract one has no objects.</summary>
  [Test]
  public void AModuleWithTheHost_ReadsItsClassesAsWell() {
    var module = Import("public static void Make(Exception e) { throw new Leaf(e); } public static bool Read(Exception e) => e.InnerException == null;",
      "public abstract class Root : Exception { public Root(Exception e) : base(\"r\", e) { } } public sealed class Leaf : Root { public Leaf(Exception e) : base(e) { } } ");
    var text = Emit(module with { Functions = [.. module.Functions, GoInnerExceptionModules.Hosted(IrExceptionClass.Exception, IrExceptionClass.Constructor(IrExceptionClass.Exception, 2)).Functions[0]] });
    Assert.That(text, Does.Contain("\tcase *plyCausedError, *Leaf:\n\t\treturn errors.Unwrap(err)\n"));
  }

  [Test]
  public void TheInnerExceptionOfAnIoError_IsRefused()
    => Assert.That(Problems(GoInnerExceptionModules.Hosted(IrExceptionClass.IoError, IrExceptionClass.Constructor(IrExceptionClass.IoError, 2))), Has.Some.Contains("PLY2151").And.Some.Contains("the inner exception of an IoError"));

  [TestCase(GoInnerExceptionCases.Source, TestName = "Go inner exception: the cases")]
  [TestCase(GoInnerExceptionCases.Classes, TestName = "Go inner exception: the cases told by class")]
  public void TheCases_HaveNoProblem(string source) => Assert.That(Problems(PrototypeFixture.Import("S.cs", source)), Is.Empty);

}
