using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Files that declare types and no static class (#3640): the C# written for the module, used by code outside
/// it, against the C# compiler's build of the original with the same code.
/// </summary>
[TestFixture]
public sealed class CSharpTypeModuleTests {

  private static IrModule Import(params string[] sources) {
    var result = CSharpFrontend.Import([.. sources.Select((source, index) => new CSharpSource($"File{index}.cs", source))]);
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static string User(string body) => $"public static class User {{ public static int F(int n) {{ {body} }} }}";

  /// <summary>Test design 1: code outside the module uses its types as it uses the original's.</summary>
  [TestCase("public sealed class Counter { int _n; public int Add(int by) { _n += by; return _n; } }", "var c = new Counter(); c.Add(n); return c.Add(3) * 10 + c.Add(n);")]
  [TestCase("internal sealed class Bits { readonly byte[] _data; int _at; public Bits(byte[] data) { _data = data; } public int Next() { var bit = _data[_at >> 3] >> 7 - (_at & 7) & 1; ++_at; return bit; } }",
    "var b = new Bits(new byte[] { 0xA5, (byte)n }); var r = 0; for (var i = 0; i < 16; ++i) r = r << 1 | b.Next(); return r;")]
  [TestCase("public sealed record Point(int X, int Y) { public int Sum => X + Y; }", "return new Point(n, 2).Sum * 10 + (new Point(n, 2) == new Point(1, 2) ? 1 : 0);")]
  [TestCase("public interface IStep { int Next(int x); } public sealed class Up : IStep { public int Next(int x) => x + 1; } public sealed class Twice : IStep { public int Next(int x) => x * 2; }",
    "IStep s = new Up(); if (n > 2) s = new Twice(); return s.Next(n);")]
  [TestCase("public enum Mode { Off, On = 5 } public sealed class Switch { public Mode Mode = Mode.Off; public void Flip() { Mode = Mode == Mode.On ? Mode.Off : Mode.On; } }",
    "var s = new Switch(); s.Flip(); if (n > 2) s.Flip(); return (int)s.Mode;")]
  [TestCase("internal sealed class Entry { public string Name { get; init; } = \"none\"; public string Path => \"/\" + Name; }", "return new Entry { Name = \"n\" + n }.Path.Length * 10 + new Entry().Path.Length;")]
  public void Types_ServeCodeOutsideTheModule(string types, string body) {
    var emitted = LegalizedCSharp.Emit(Import(types)).Single().Content;
    Assert.That(emitted, Does.Contain("Module {"));
    var translated = GeneratedCSharp.Compile(emitted.Replace("public static class ", "static class ") + User(body), false);
    var original = GeneratedCSharp.Compile($"{types} {User(body)}", false);
    foreach (var argument in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(translated.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }
  }

  /// <summary>Test design 1: a static method of a struct is a function of the module, public also where the struct is internal.</summary>
  [TestCase("public")]
  [TestCase("internal")]
  public void StaticMethodOfAStruct_IsAPublicFunction(string accessibility) {
    var types = $"{accessibility} struct Pair {{ public int A; public int B; public static int Pack(int a) => a * 31 + Low; static int Hidden() => 1; const int Low = 7; }}";
    var module = Import(types);
    var original = GeneratedCSharp.Compile($"#pragma warning disable CS0649\n{types} {User("return Pair.Pack(n);")}", false);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("Pair_Pack", [5])), Is.EqualTo(original.Outcome(new PrototypeCall("F", [5]))));
    Assert.That(module.Functions.Select(function => (function.Name, function.IsPublic)), Is.EquivalentTo(new[] { ("Pair_Pack", true), ("Pair_Hidden", false) }));
  }

  /// <summary>Test design 2: any of the types may stand alone, and several files make one module.</summary>
  [TestCase("E", "public enum E { A, B }")]
  [TestCase("I", "public interface I { int M(); }")]
  [TestCase("S", "public struct S { public int X; }")]
  [TestCase("S", "namespace N; public readonly record struct S(int X);")]
  [TestCase("A B", "public sealed class A { public B Other = new(); }", "public sealed class B { public int X; }")]
  public void Types_StandAlone(string names, params string[] sources) {
    var module = Import(sources);
    Assert.That(module.Types.Select(type => type.Name), Is.EquivalentTo(names.Split(' ')));
    Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(module).Single().Content, false).ClassName, Is.EqualTo(names[0] + "Module"));
  }

  /// <summary>Test design 3: the module is called after the first public type, else the first, by a name nothing has.</summary>
  [TestCase("BModule", "class A { } public class B { } public class C { }")]
  [TestCase("AModule", "enum A { X } class B { }")]
  [TestCase("CModule_2", "public class C { } public class CModule { }")]
  [TestCase("DModule", "delegate int F(int x); public class D { }")]
  [TestCase("BModule", "class A { }", "public class B { }")]
  public void Module_IsCalledAfterItsFirstPublicType(string name, params string[] sources) => Assert.That(Import(sources).Name, Is.EqualTo(name));

  /// <summary>Test design 4: the types are public where none is in the source, and as declared where one is.</summary>
  [TestCase("class A { } interface I { } enum E { X }", "A I E")]
  [TestCase("class A { } interface I { } enum E { X } public class P { }", "P")]
  [TestCase("class A { } interface I { } public enum E { X }", "E")]
  public void Types_ArePublicWhereNoneIs(string source, string shown) {
    var types = Import(source).Types;
    var names = types.Where(type => type switch {
      IrEnumType declared => declared.IsPublic,
      IrInterfaceType declared => declared.Visibility == IrVisibility.Public,
      _ => ((IrClassType)type).Visibility == IrVisibility.Public
    }).Select(type => type.Name);
    Assert.That(names, Is.EquivalentTo(shown.Split(' ')));
  }

  /// <summary>Test design 4: a member that is not public stays so.</summary>
  [Test]
  public void Members_KeepTheirVisibility() {
    var type = (IrClassType)Import("class A { public int M() => N(); internal int N() => 1; }").Types.Single();
    Assert.That(type.Methods.Select(method => (method.Name, method.Visibility)), Is.EqualTo(new[] { ("M", IrVisibility.Public), ("N", IrVisibility.Internal) }));
  }

  /// <summary>Test design 5 and 6: files that make no module, and a member the subset does not have.</summary>
  [TestCase("", "a file that declares no class, struct, interface or enum")]
  [TestCase("namespace N;\n", "a file that declares no class, struct, interface or enum")]
  [TestCase("public delegate int F(int x);", "a file that declares no class, struct, interface or enum")]
  [TestCase("public sealed class Box<T> { public T Value; }", "a file of types that take their form from a use, such as a generic class")]
  [TestCase("public ref struct Reader { int _at; public int Next() => _at++; }", "a file of types that take their form from a use, such as a generic class")]
  [TestCase("public ref struct Reader { int _at; public int Next() => _at < 9 ? _at++ : throw new System.IO.InvalidDataException(\"end\"); }", "a file of types that take their form from a use, such as a generic class")]
  [TestCase("public sealed class A { ~A() { } }", "a finalizer")]
  [TestCase("public partial class A { partial void M(); }", "a partial method")]
  public void File_IsRefusedByName(string source, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", "#pragma warning disable\n" + source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { (CSharpFrontend.Unsupported, $"'{what}' is not supported yet") }));
  }

}
