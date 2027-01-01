using System;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An unread store to the <c>name</c> or the <c>length</c> of a class or a function (#2822): the TypeError of strict code where the
/// store runs, nothing in a sloppy script. The expected values and messages are node's (24.22.2).
/// </summary>
[TestFixture]
public sealed class JavaScriptReadOnlyNameTests {

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("m.js", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  private static MethodInfo Compiled(IrModule module) => GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("f");

  private static Exception Innermost(Exception exception) => exception.InnerException is { } inner ? Innermost(inner) : exception;

  private const string ReadOnly = "Cannot assign to read only property ";

  /// <summary>
  /// Error paths: a module and a script with 'use strict', <c>name</c> and <c>length</c>, a class, a constructor function and a plain one,
  /// a key in brackets, a value with an effect, statements behind the store. The module does not load.
  /// </summary>
  [TestCase("export class A {}\nA.name = \"x\";\nexport function f() { return 1; }", "'name' of function 'class A {}'")]
  [TestCase("export class A {\n  m() { return 1; }\n}\nA[\"length\"] = 3;\nexport function f() { return 1; }", "'length' of function 'class A {\n  m() { return 1; }\n}'")]
  [TestCase("\"use strict\";\nclass A {}\nA.name = \"x\";\nfunction f() { return 1; }", "'name' of function 'class A {}'")]
  [TestCase("\"use strict\";\nfunction A() { this.x = 1; }\nA.length = 3;\nfunction f() { return new A().x; }", "'length' of function 'function A() { this.x = 1; }'")]
  [TestCase("export function g() { return 1; }\ng.name = \"x\";\nexport function f() { return 1; }", "'name' of function 'function g() { return 1; }'")]
  [TestCase("let n = 1;\nexport class A {}\nfunction up() { n++; return 3; }\nn = 2;\nA.length = up();\nn = 3;\nexport function f() { return n; }", "'length' of function 'class A {}'")]
  public void InStrictCode_TheModuleFailsToLoad(string source, string message) {
    var module = Imported(source);
    Assert.Multiple(() => {
      Assert.That(Innermost(Assert.Catch(() => IrInterpreter.Instantiate(module).Call("f", []))!).Message, Does.Contain(ReadOnly + message));
      var thrown = Innermost(Assert.Catch(() => Compiled(module).Invoke(null, []))!);
      Assert.That(thrown, Is.InstanceOf<NullReferenceException>());
      Assert.That(thrown.Message, Is.EqualTo(ReadOnly + message));
    });
  }

  /// <summary>
  /// Happy path: a sloppy script, whose store does nothing but evaluate its value; and just outside the rule: a static the class declares
  /// itself, which is writable, and any other static.
  /// </summary>
  [TestCase("class A {}\nA.name = \"x\";\nfunction f() { return 1; }", 1)]
  [TestCase("function A() { this.x = 4; }\nA.length = 3;\nfunction f() { return new A().x; }", 4)]
  [TestCase("let n = 0;\nfunction A() { n = 5; }\nfunction up() { n++; return 1; }\nA.length = up();\nn += 10;\nfunction f() { return n; }", 11)]
  [TestCase("export class A { static name = \"q\"; }\nA.name = \"x\";\nexport function f() { return 1; }", 1)]
  [TestCase("export class A { static length() { return 2; } }\nexport function f() { return A.length(); }", 2)]
  [TestCase("export class A {}\nA.T = 2;\nexport function f() { return 1; }", 1)]
  public void WhereTheStoreDoesNotThrow_TheModuleLoads(string source, int expected) {
    var module = Imported(source);
    Assert.Multiple(() => {
      Assert.That(Convert.ToInt32(IrInterpreter.Instantiate(module).Call("f", [])), Is.EqualTo(expected));
      Assert.That(Convert.ToInt32(Compiled(module).Invoke(null, [])), Is.EqualTo(expected));
    });
  }

  /// <summary>A store in a function throws where it runs, once a call reaches it, and a catch finds a TypeError; a sloppy function goes on.</summary>
  [TestCase("export class A {}\nexport function f(k) { if (k > 1) { A.name = \"x\"; k = 7; } return \"\" + k; }", 1.0, "1")]
  [TestCase("export class A {}\nexport function f(k) { try { if (k > 1) { A.name = \"x\"; } return \"no\"; } catch (e) { return e instanceof TypeError ? \"TypeError\" : \"other\"; } }", 2.0, "TypeError")]
  [TestCase("export class A { static set(k) { try { A.length = k; return \"no\"; } catch (e) { return \"thrown\"; } } }\nexport function f(k) { return A.set(k); }", 2.0, "thrown")]
  [TestCase("function A() {}\nfunction f(k) { \"use strict\"; try { A.length = k; return \"no\"; } catch (e) { return \"thrown\"; } }", 2.0, "thrown")]
  [TestCase("function A() {}\nfunction f(k) { A.length = k; return \"no\"; }", 2.0, "no")]
  public void InAFunction_TheStoreThrowsWhereItRuns(string source, double argument, string expected) {
    var module = Imported(source);
    Assert.Multiple(() => {
      Assert.That(IrInterpreter.Instantiate(module).Call("f", [argument]), Is.EqualTo(expected));
      Assert.That(Compiled(module).Invoke(null, [argument]), Is.EqualTo(expected));
    });
  }

  /// <summary>A name that is not only the class's - a parameter, a variable that is assigned - keeps what a store to it does today.</summary>
  [TestCase("export class A {}\nclass O { constructor() { this.name = 1; } }\nexport function f() { return g(new O()); }\nfunction g(A) { A.name = 2; return A.name; }", 2)]
  public void AnotherVariableOfTheName_IsLeftAlone(string source, int expected)
    => Assert.That(Convert.ToInt32(IrInterpreter.Instantiate(Imported(source)).Call("f", [])), Is.EqualTo(expected));

}
