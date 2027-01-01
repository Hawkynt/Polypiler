using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Tests.Objects;

/// <summary>
/// <see cref="IrStaticFields.Rebound"/> (#4713): a module whose globals a pass replaced has classes that name the
/// new ones, in every place a declaration, a type, a statement or an expression names such a class, and computes
/// what it computed before.
/// </summary>
[TestFixture]
public sealed class IrStaticFieldsTests {

  /// <summary>Names the class K, whose static field is replaced, in every kind of place.</summary>
  private const string Source = """
    using System;
    using System.Collections.Generic;

    public interface IHeld { K Held { get; } }
    public interface IWide : IHeld { int Wide(); }
    public class K {
      public static int Made = C.Seven() + 1;
      public static readonly int[] Row = C.Row(3);
      public int N; public K Next;
      public K(int n) { N = n; ++Made; }
      public virtual int Sum() => N + (Next == null ? 0 : Next.Sum());
    }
    public sealed class D : K, IWide {
      private readonly List<K> _all;
      public D(int n) : base(n) { _all = new List<K>(); _all.Add(this); Held = this; }
      public K Held { get; private set; }
      public int Wide() => _all.Count;
      public override int Sum() => base.Sum() * 2;
    }
    public class Box<T> { private T _value; public Box(T value) { _value = value; } public T Value => _value; }
    public sealed class Failed : Exception { public static int Count = C.Seven() * 2; public K Cause { get; } public Failed(K cause) { Cause = cause; } }
    public sealed class Plain { public static readonly int Fixed = 3; public int M = 4; }
    public sealed class Alone { public int Z = 5; }

    public static class C {
      private static K _last;

      public static int Seven() => 7;
      public static int[] Row(int n) { var row = new int[n]; for (var i = 0; i < n; ++i) row[i] = i + 5; return row; }
      private static void Put(ref K place, K value) { place = value; }
      private static T Same<T>(T value) => value;
      private static IEnumerable<K> Three() { yield return new K(1); yield return new D(2); yield return new K(3); }

      public static int Static() { K.Made += 2; return K.Made * 100 + K.Row[2] + Plain.Fixed + new Plain().M + new Alone().Z; }
      public static int Chain() { var k = new K(1); k.Next = new D(4); k.Next.Next = new K(3); return k.Sum(); }
      public static int Shape() { IWide d = new D(6); return d.Held.N * 10 + d.Wide(); }
      public static int Generic() => new Box<K>(new K(8)).Value.N + new Box<Box<K>>(new Box<K>(new K(1))).Value.Value.N + Same(new K(2)).N;
      public static int Global() { _last = new K(3); _last = _last.Next ?? _last; return _last.N; }
      public static int Reference() { K k = null; Put(ref k, new K(11)); return k.N; }
      public static int Test(int n) { K k = n > 0 ? new D(n) : new K(n); if (k is D d) return d.Wide() + d.N; return -1; }
      public static int Lists() { var s = 0; var map = new Dictionary<int, K> { [1] = new K(2), [2] = new D(3) }; foreach (var pair in map) s += pair.Value.N; var row = new K[] { new K(4), new D(5) }; for (var i = 0; i < row.Length; ++i) s = s * 10 + row[i].N; return s; }
      public static int Sequence() { var s = 0; foreach (var k in Three()) s = s * 10 + k.N; return s; }
      public static int Closure() { var k = new K(2); Func<K, int> add = other => { k = other; return k.N + K.Made * 0; }; return add(new K(7)) * 10 + k.N; }
      public static int Caught(int n) { try { if (n > 1) throw new Failed(new K(n)); return n; } catch (Failed e) { return e.Cause.N * 100 + Failed.Count; } }
    }
    """;

  private static readonly (string Function, object[] Arguments, int Expected)[] _calls = [
    ("Static", [], 1019), ("Chain", [], 15), ("Shape", [], 61), ("Generic", [], 11), ("Global", [], 3), ("Reference", [], 11),
    ("Test", [3], 4), ("Test", [0], -1), ("Lists", [], 545), ("Sequence", [], 123), ("Closure", [], 77), ("Caught", [1], 1), ("Caught", [4], 414)
  ];

  private static IrModule Import(string source) {
    var result = CSharpFrontend.Import("C.cs", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>The module with a pass's own copy of some globals, as <see cref="LibraryLegalization"/> leaves them: every expression names the new ones, the classes the old ones.</summary>
  private static IrModule Replaced(IrModule module) {
    // Every 32-bit sum and product is written another way, as a target with helpers of its own does.
    var library = new IrModule("Library", []);
    return LibraryLegalization.Lower(module, () => library, (expression, _) => expression is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Multiply, Type: var type } sum && type == IrType.I32
      ? new IrUnary(IrUnaryOp.BitNot, new IrUnary(IrUnaryOp.BitNot, sum with { })) : null);
  }

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  private static IrClassType ClassOf(IrModule module, string name) => module.Types.OfType<IrClassType>().Single(type => type.Name == name);

  [Test]
  public void ALegalizedInitializer_IsTheStaticFieldOfItsClass() {
    var module = Import(Source);
    var legalized = Replaced(module);
    Assert.That(Problems(legalized), Is.Empty);
    foreach (var type in legalized.Types.OfType<IrClassType>())
      Assert.That(type.StaticFields.All(field => legalized.Globals.Contains(field, ReferenceEqualityComparer.Instance)), type.Name);
    Assert.That(legalized.Globals.Single(global => global.Name == "K.Made").Initializer, Is.InstanceOf<IrUnary>());
    foreach (var (function, arguments, expected) in _calls) {
      Assert.That(IrInterpreter.Call(module, function, arguments), Is.EqualTo(expected), function);
      Assert.That(IrInterpreter.Call(legalized, function, arguments), Is.EqualTo(expected), function + ", legalized");
    }
  }

  [Test]
  public void TheModuleGiven_StaysAsItIs() {
    var module = Import(Source);
    var before = IrPrinter.Print(module);
    var legalized = Replaced(module);
    Assert.That(IrPrinter.Print(module), Is.EqualTo(before));
    Assert.That(Problems(module), Is.Empty);
    Assert.That(ClassOf(legalized, "K"), Is.Not.SameAs(ClassOf(module, "K")));
    Assert.That(ClassOf(legalized, "D").Base, Is.SameAs(ClassOf(legalized, "K")));
    Assert.That(ClassOf(legalized, "K").Constructors, Is.EqualTo(ClassOf(module, "K").Constructors));
  }

  /// <summary>Boundary: a class without globals that names none of those with some keeps its declaration.</summary>
  [Test]
  public void AClassWithoutGlobals_KeepsItsDeclaration() {
    var module = Import(Source);
    Assert.That(ClassOf(Replaced(module), "Alone"), Is.SameAs(ClassOf(module, "Alone")));
  }

  /// <summary>A structure, an optional, a function value and the boundary of frozen Arrays may name the class too, which no C# source gives.</summary>
  [Test]
  public void DeclarationsNoSourceGives_NameTheNewClass() {
    var module = Import(Source);
    var held = new IrStructType("Held") { IsEquatable = true };
    var member = new IrField("Of", IrType.Object(ClassOf(module, "K")), false);
    held.Define([member, new IrField("N", IrType.I32, false)]);
    held.Nest(new IrNesting("Held", ClassOf(module, "K")));
    var local = new IrLocal("held", IrType.Struct(held));
    var k = IrType.Object(ClassOf(module, "K"));
    var function = new IrFunction("InStruct", true, IrType.I32, [], [local], new IrBlock([
      new IrDeclare(local, new IrStructNew(local.Type, [new IrNull(k), new IrConst(IrType.I32, 4)])),
      new IrFieldStore(new IrLocalRef(local), member, new IrNull(k)),
      new IrReturn(new IrConditional(new IrIsNull(new IrFieldLoad(new IrLocalRef(local), member)), new IrFieldLoad(new IrLocalRef(local), held.Fields[1]), new IrConst(IrType.I32, 0)))
    ]));
    var wide = module.Globals.Single(global => global.Name == "K.Row");
    var legalized = Replaced(module with {
      Types = [.. module.Types, held],
      Functions = [.. module.Functions, function],
      FrozenBoundary = new IrFrozenBoundary([member], [wide], [], [], [])
    });
    var made = (IrStructType)legalized.Types.Single(type => type.Name == "Held");
    Assert.That(made.Fields[0].Type.ClassType, Is.SameAs(ClassOf(legalized, "K")));
    Assert.That((made.IsEquatable, made.Nesting!.Outer), Is.EqualTo((true, (IrTypeDeclaration)ClassOf(legalized, "K"))));
    Assert.That(legalized.FrozenBoundary.Marks(made.Fields[0]) && legalized.FrozenBoundary.Marks(legalized.Globals.Single(global => global.Name == "K.Row")));
    Assert.That(IrInterpreter.Call(legalized, "InStruct", []), Is.EqualTo(4));
  }

  /// <summary>Equivalence: a type of every kind and a node of every kind that names a declaration, a variable, a field or a global names the new one.</summary>
  [Test]
  public void EveryKindOfTypeAndNode_NamesTheNewOnes() {
    var shape = new IrInterfaceType("IOne");
    var one = new IrClassType("One") { IsSealed = true };
    var bare = new IrClassType("Bare");
    var other = new IrStructType("Other", [new IrField("N", IrType.I32, false)]);
    other.Nest(new IrNesting("Other", null));
    var self = IrType.Object(one);
    var field = new IrField("Next", self, false);
    var instance = new IrGlobal("One.Instance", self, new IrNull(self)) { Mutability = IrGlobalMutability.Mutable };
    shape.DefineMembers([], [new IrProperty("Next", self)], []);
    one.Define([field]);
    one.Inherit(null, [shape]);
    one.Nest(new IrNesting("One", null));
    one.DefineMembers([new IrConstructor("One.ctor")], [], [new IrProperty("Next", self) { BackingField = field }], []);
    one.DefineInstance(instance);
    one.DefineValue("One.Equals", [field], "One.Text", "One.Hash");
    bare.Define([]);

    IrType[] types = [
      self, IrType.Object(shape), IrType.Struct(other), IrType.Array(self), IrType.Span(self), IrType.ReadOnlySpan(self), IrType.Memory(self), IrType.ReadOnlyMemory(self), IrType.List(self),
      IrType.Map(IrType.I32, self, MapOrder.Insertion), IrType.Set(self, MapOrder.Insertion), IrType.Sequence(self, true), IrType.Cursor(self), IrType.Async(self, true), IrType.Pointer(IrType.I32),
      IrType.Function(self, self), IrType.Union(self, IrType.I32), IrType.Optional(self, IrMissing.Undefined), IrType.Object(bare), IrType.I32
    ];
    var locals = types.Select((type, index) => new IrLocal("v" + index, type)).ToList();
    var reference = new IrLocal("r", self) { Mode = IrLocalMode.Ref };
    var (held, map, list, union) = (new IrLocalRef(locals[0]), new IrLocalRef(locals[9]), new IrLocalRef(locals[8]), locals[16]);
    var nothing = new IrBlock([]);
    var body = new IrBlock([
      new IrRefStore(reference, new IrRefLoad(reference)),
      new IrGlobalAssign(instance, new IrGlobalRef(instance)),
      new IrFieldStore(held, field, new IrFieldLoad(held, field)),
      new IrAssign(union, new IrUnionOf(union.Type, 0, held)),
      new IrAssign(locals[0], new IrBlockValue(new IrBlock([new IrAssign(locals[0], new IrNull(self))]), new IrBind(locals[0], held))),
      new IrFor(new IrTypeTest(held, self), nothing, nothing) { PerIteration = [locals[0]] },
      new IrForEachCollection(map, EnumerationMode.Checked, null, locals[0], nothing),
      new IrForEachCollection(list, EnumerationMode.Checked, locals[0], null, nothing),
      new IrUsing(locals[0], held, new IrMethod("Dispose", "One.Dispose", false), nothing),
      new IrTry(nothing, [new IrCatch(one, locals[0], null, nothing), new IrCatch(one, null, null, nothing)], null)
    ]);
    var origin = new IrGenericOrigin("F", ["T"], [self], [new IrGenericConstraint("T", IrGenericConstraintKind.Interface) { Interface = IrType.Object(shape) }, new IrGenericConstraint("T", IrGenericConstraintKind.New)]);
    var replaced = instance with { };
    var module = new IrModule("M", [new IrFunction("F", true, self, [.. locals, reference], [], body) { Origin = origin }]) { Types = [shape, one, bare, other], Globals = [replaced] };
    var rebound = IrStaticFields.Rebound(module);

    Assert.That(IrPrinter.Print(rebound), Is.EqualTo(IrPrinter.Print(module)));
    var made = ClassOf(rebound, "One");
    var function = rebound.Functions[0];
    Assert.That(made.Instance, Is.SameAs(rebound.Globals[0]));
    Assert.That((made.Equality, made.EqualityFields.Single(), made.Text, made.Hash), Is.EqualTo(("One.Equals", made.Fields[0], "One.Text", "One.Hash")));
    Assert.That(made.Properties[0].BackingField, Is.SameAs(made.Fields[0]));
    Assert.That(made.Interfaces.Single(), Is.SameAs(rebound.Types[0]).And.Not.SameAs(shape));
    Assert.That((rebound.Types[2], rebound.Types[3]), Is.EqualTo(((IrTypeDeclaration)bare, (IrTypeDeclaration)other)));
    Assert.That((function.Origin!.TypeArguments[0].ClassType, function.Origin.Constraints[0].Interface!.Declaration, function.Origin.Constraints[1].Interface), Is.EqualTo((made, rebound.Types[0], (IrType?)null)));

    var old = new HashSet<IrTypeDeclaration>([shape, one], ReferenceEqualityComparer.Instance);
    bool Old(IrType type) => type.Declaration is { } declaration && old.Contains(declaration)
      || new[] { type.Element, type.Key, type.Underlying, type.Signature?.Result }.OfType<IrType>().Concat(type.Signature?.Parameters ?? []).Concat(type.UnionType?.Members ?? []).Any(Old);
    Assert.That(function.Parameters.Where(parameter => Old(parameter.Type)), Is.Empty);
    Assert.That(function.Parameters.Zip(types, (parameter, type) => (parameter.Type.Kind, parameter.Type.Missing, parameter.Type.IsValueTask, parameter.Type.Restartable)),
      Is.EqualTo(types.Select(type => (type.Kind, type.Missing, type.IsValueTask, type.Restartable)).Append((IrTypeKind.Object, default, false, false)).Take(types.Length)));
    Assert.That(IrTree.Nodes(function.Body).Where(node => Old(node.Type) || node is IrLocalRef { Local: var read } && !function.Parameters.Contains(read, ReferenceEqualityComparer.Instance)), Is.Empty);
    Assert.That(((IrTry)function.Body.Statements[^1]).Catches.Select(clause => clause.Class), Is.All.SameAs(made));
    Assert.That(((IrUsing)function.Body.Statements[^2]).Resource, Is.SameAs(function.Parameters[0]));
  }

  /// <summary>Boundary: nothing replaced, nothing rebuilt; a static field without a global of its name is left for the verifier to name.</summary>
  [Test]
  public void AModuleWithItsOwnGlobals_IsTheSameOne() {
    var module = Import(Source);
    Assert.That(IrStaticFields.Rebound(module), Is.SameAs(module));
    var without = module with { Globals = [.. module.Globals.Where(global => global.Name != "K.Made")] };
    Assert.That(IrStaticFields.Rebound(without), Is.SameAs(without));
    Assert.That(Problems(without), Has.Some.Contains("the static field 'K.Made' is not a global of the module"));
    Assert.That(() => IrStaticFields.Rebound(null!), Throws.ArgumentNullException);
  }

}
