using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// A call or a method group as the first thing that names an instantiation of a generic class (#3487),
/// held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpGenericFirstUseTests {

  private const string Box = """
    public sealed class Box<T> {
      private readonly T _kept;
      public Box(T kept) { this._kept = kept; }
      public T Get() => this._kept;
      public T Or(T other, bool take) => take ? other : this._kept;
      public Box<T> Same() => this;
      public static T Id(T value) => value;
      public static Box<T> Of(T value) => new Box<T>(value);
    }
    """;

  private static IrModule AgreesWithDotNet(string types, string members) {
    var source = $"using System; {types} public static class Snippet {{ {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in new[] { -1, 0, 1, 2 }) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back");
      }
    });
    return module;
  }

  private static int Instantiations(IrModule module) => module.Types.OfType<IrClassType>().Count(type => type.Origin is not null);

  /// <summary>Test design 1: a method called on a new object.</summary>
  [TestCase("public static int F(int n) => new Box<int>(n).Get();")]
  [TestCase("public static int F(int n) => (new Box<int>(n)).Get();")]
  [TestCase("public static int F(int n) => new Box<int>(n).Same().Same().Get();")]
  [TestCase("public static int F(int n) { new Box<int>(n).Get(); return n; }")]
  public void MethodOfANewObject_IsCalled(string members)
    => Assert.That(Instantiations(AgreesWithDotNet(Box, members)), Is.EqualTo(1));

  /// <summary>Test design 2: a static method, and a method of the object a static method returns.</summary>
  [TestCase("public static int F(int n) => Box<int>.Id(n);")]
  [TestCase("public static int F(int n) => Box<int>.Of(n).Get();")]
  public void StaticMethod_IsCalled(string members)
    => Assert.That(Instantiations(AgreesWithDotNet(Box, members)), Is.EqualTo(1));

  /// <summary>Test design 3: a method group as a function value.</summary>
  [TestCase("public static int F(int n) { Func<int> get = new Box<int>(n).Get; return get(); }")]
  [TestCase("public static int F(int n) { Func<int, int> id = Box<int>.Id; return id(n); }")]
  public void MethodGroup_IsAFunctionValue(string members)
    => Assert.That(Instantiations(AgreesWithDotNet(Box, members)), Is.EqualTo(1));

  /// <summary>Test design 4 and 5: the first use inside another generic definition, several instantiations, one used twice.</summary>
  [TestCase("public static int F(int n) => G(n); private static T G<T>(T value) => new Box<T>(value).Get();", "", 1)]
  [TestCase("public static int F(int n) => new Outer<int>(n).Twice();", "public sealed class Outer<T> { private readonly T _kept; public Outer(T kept) { _kept = kept; } public T Twice() => Box<T>.Of(new Box<T>(_kept).Get()).Get(); }", 2)]
  [TestCase("public static long F(int n) => new Box<int>(n).Get() + new Box<long>(n * 3L).Get();", "", 2)]
  [TestCase("public static int F(int n) => new Box<int>(n).Get() + new Box<int>(5).Get();", "", 1)]
  public void EachInstantiation_IsOneClass(string members, string types, int classes)
    => Assert.That(Instantiations(AgreesWithDotNet(Box + types, members)), Is.EqualTo(classes));

  /// <summary>Test design 6: the receiver comes before the arguments, each evaluated once.</summary>
  [Test]
  public void Receiver_ComesBeforeTheArguments()
    => AgreesWithDotNet(Box, "private static int _trace; private static int Step(int value) { _trace = _trace * 10 + value; return value; } "
      + "public static int F(int n) { _trace = 0; var got = new Box<int>(Step(1)).Or(Step(2), Step(3) > n); return _trace * 10 + got; }");

  /// <summary>Test design 7: a constructor that throws ends the call.</summary>
  [Test]
  public void ConstructorThatThrows_EndsTheCall()
    => AgreesWithDotNet("public sealed class Part<T> { private readonly T _kept; public Part(T kept, int size) { if (size < 1) throw new InvalidOperationException(\"size\"); _kept = kept; } public T Get() => _kept; }",
      "public static int F(int n) => new Part<int>(7, n).Get();");

  /// <summary>Test design 8: what the class is refused for is named.</summary>
  [TestCase("public sealed class Bad<T> { public static int Made; public T Get(T value) => value; }", "new Bad<int>().Get(n)", "a static field of a generic class")]
  [TestCase("public sealed class Bad<T> { public U Get<U>(U value) => value; }", "new Bad<int>().Get<int>(n)", "Bad.Get")]
  public void ClassOutsideTheSubset_IsRefused(string type, string call, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", $"{type} public static class Snippet {{ public static int F(int n) => {call}; }}");
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

}
