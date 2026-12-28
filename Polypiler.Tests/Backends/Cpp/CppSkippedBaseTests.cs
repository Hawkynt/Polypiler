using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A constructor that skips its base classes (#3228), as that of an object literal among the objects of a
/// class: C++ calls the default constructor of a base class nobody names, which the class may lack and
/// which may do something the source does not.
/// </summary>
[TestFixture]
public sealed class CppSkippedBaseTests {

  /// <summary>The constructor a class has.</summary>
  public enum Made {

    /// <summary>None.</summary>
    Not,

    /// <summary>One without parameters and statements.</summary>
    Empty,

    /// <summary>One without parameters that counts its calls and stores 7.</summary>
    Counting,

    /// <summary>One with a parameter, which counts its calls and stores it.</summary>
    WithParameter

  }

  private static readonly IrGlobal _count = new("count", IrType.I32, I(0));

  private static IrExpr Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrExpr Times(IrExpr left, int right) => Bin(IrBinaryOp.Multiply, left, I(right));

  /// <summary>The constructor of a class of one field, and its function; <paramref name="above"/> is the constructor it begins with.</summary>
  private static (IrConstructor[] Constructors, IrFunction[] Functions) Constructor(IrClassType type, IrField field, Made made, IrConstructor? above = null, Made madeAbove = Made.Not) {
    if (made == Made.Not)
      return ([], []);

    var self = L("this", IrType.Object(type));
    var start = L("start", IrType.I32);
    var body = new List<IrStmt>();
    if (above is not null)
      body.Add(new IrExprStmt(new IrCall(above.Function, IrType.Void, madeAbove == Made.WithParameter ? [R(self), I(7)] : [R(self)])));
    if (made != Made.Empty) {
      body.Add(new IrGlobalAssign(_count, Add(new IrGlobalRef(_count), I(1))));
      body.Add(new IrFieldStore(R(self), field, made == Made.WithParameter ? R(start) : I(7)));
    }

    var constructor = new IrConstructor(type.Name + ".ctor");
    return ([constructor], [Function(constructor.Function, false, IrType.Void, made == Made.WithParameter ? [self, start] : [self], [.. body])]);
  }

  /// <summary>
  /// <c>Leaf</c> skips <c>Middle</c> and <c>Root</c>; <c>Skipped</c> gives the calls of a constructor and the three
  /// fields of a leaf made with 3, a digit each.
  /// </summary>
  private static IrModule Lineage(Made root, Made middle) {
    var (rootType, middleType, leafType) = (new IrClassType("Root"), new IrClassType("Middle"), new IrClassType("Leaf"));
    var (x, m, y) = (new IrField("x", IrType.I32, false), new IrField("m", IrType.I32, false), new IrField("y", IrType.I32, false));
    middleType.Inherit(rootType, []);
    leafType.Inherit(middleType, []);
    rootType.Define([x]);
    middleType.Define([m]);
    leafType.Define([y]);
    var ofRoot = Constructor(rootType, x, root);
    var ofMiddle = Constructor(middleType, m, middle, ofRoot.Constructors.FirstOrDefault(), root);
    var skipping = new IrConstructor("Leaf.ctor") { SkipsBase = true };
    rootType.DefineMembers(ofRoot.Constructors, [], [], []);
    middleType.DefineMembers(ofMiddle.Constructors, [], [], []);
    leafType.DefineMembers([skipping], [], [], []);
    var (self, value, made) = (L("this", IrType.Object(leafType)), L("value", IrType.I32), L("made", IrType.Object(leafType)));
    return new IrModule("Bodies", [
      .. ofRoot.Functions, .. ofMiddle.Functions,
      Function("Leaf.ctor", false, IrType.Void, [self, value], new IrFieldStore(R(self), y, R(value))),
      Function("Skipped", IrType.I32, [], new IrDeclare(made, new IrNew(IrType.Object(leafType), skipping, [I(3)])),
        new IrReturn(Add(Times(new IrGlobalRef(_count), 1000), Add(Times(new IrFieldLoad(R(made), x), 100), Add(Times(new IrFieldLoad(R(made), m), 10), new IrFieldLoad(R(made), y))))))
    ]) { Types = [rootType, middleType, leafType], Globals = [_count] };
  }

  private static string Header(IrModule module) => CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content;

  /// <summary>The protected members a class of the header ends with, one line each; empty when it has none.</summary>
  private static string Protected(string header, string name) {
    var body = header[header.IndexOf($"class {name} :", StringComparison.Ordinal)..];
    body = body[..body.IndexOf("\n};", StringComparison.Ordinal)];
    const string Label = "\nprotected:\n";
    var at = body.IndexOf(Label, StringComparison.Ordinal);
    return at < 0 ? "" : string.Join('|', body[(at + Label.Length)..].Split('\n').Select(line => line.Trim()));
  }

  private const string Tag = "struct ply_unmade {};|";

  /// <summary>Test design 1 to 6: each class of the lineage gets the member the specification names, and no constructor of it runs.</summary>
  [TestCase(Made.WithParameter, Made.WithParameter, "Root() = default;", "Middle() = default;")]
  [TestCase(Made.WithParameter, Made.Counting, "Root() = default;", Tag + "explicit Middle(ply_unmade) {}")]
  [TestCase(Made.Counting, Made.WithParameter, Tag + "explicit Root(ply_unmade) {}", "explicit Middle(ply_unmade unmade) : Root(unmade) {}")]
  [TestCase(Made.Counting, Made.Counting, Tag + "explicit Root(ply_unmade) {}", "explicit Middle(ply_unmade unmade) : Root(unmade) {}")]
  [TestCase(Made.Counting, Made.Not, Tag + "explicit Root(ply_unmade) {}", "explicit Middle(ply_unmade unmade) : Root(unmade) {}")]
  [TestCase(Made.Not, Made.Not, "", "")]
  [TestCase(Made.Empty, Made.WithParameter, "", "Middle() = default;")]
  [TestCase(Made.Empty, Made.Not, "", "")]
  [Category("Slow")]
  public void SkippingConstructor_RunsNoConstructorOfItsBases(Made root, Made middle, string ofRoot, string ofMiddle) {
    var module = Lineage(root, middle);
    Assert.That(CppEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "Skipped", []), Is.EqualTo(3));
    var header = Header(module);
    Assert.That((Protected(header, "Root"), Protected(header, "Middle"), Protected(header, "Leaf")), Is.EqualTo((ofRoot, ofMiddle, "")), header);
    CompileAndRunAllStandards(module, """
      #include "bodies.hpp"
      #include <iostream>
      int main() { std::cout << bodies::skipped(); }
      """, output => Assert.That(output, Is.EqualTo("3")));
  }

  /// <summary>Test design 7: a class nobody skips is written as before, beside one that is skipped.</summary>
  [Test, Category("Slow")]
  public void ClassesNobodySkips_GetNoMember() {
    var module = Lineage(Made.Counting, Made.Counting);
    var (other, derived) = (new IrClassType("Other"), new IrClassType("Derived"));
    var (a, b) = (new IrField("a", IrType.I32, false), new IrField("b", IrType.I32, false));
    derived.Inherit(other, []);
    other.Define([a]);
    derived.Define([b]);
    var ofOther = Constructor(other, a, Made.WithParameter);
    var ofDerived = Constructor(derived, b, Made.Counting, ofOther.Constructors[0], Made.WithParameter);
    other.DefineMembers(ofOther.Constructors, [], [], []);
    derived.DefineMembers(ofDerived.Constructors, [], [], []);
    var made = L("made", IrType.Object(derived));
    module = module with {
      Types = [.. module.Types, other, derived],
      Functions = [.. module.Functions, .. ofOther.Functions, .. ofDerived.Functions,
        Function("Chained", IrType.I32, [], new IrDeclare(made, new IrNew(IrType.Object(derived), ofDerived.Constructors[0], [])),
          new IrReturn(Add(Times(new IrGlobalRef(_count), 100), Add(Times(new IrFieldLoad(R(made), a), 10), new IrFieldLoad(R(made), b)))))]
    };
    Assert.That(CppEmitter.Check(module), Is.Empty);
    var header = Header(module);
    Assert.That((Protected(header, "Other"), Protected(header, "Derived")), Is.EqualTo(("", "")), header);
    CompileAndRunAllStandards(module, """
      #include "bodies.hpp"
      #include <iostream>
      int main() { std::cout << bodies::chained(); }
      """, output => Assert.That(output, Is.EqualTo("277")));
  }

}
