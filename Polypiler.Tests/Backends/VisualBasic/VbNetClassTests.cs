using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Classes, hierarchies and interfaces in Visual Basic .NET (#3202): the generated file, compiled by
/// Roslyn with the options of its project, computes what the IR interpreter computes, and each row of the
/// lowering table of <c>docs/architecture/VISUALBASIC-BACKEND.md</c> has its form.
/// </summary>
[TestFixture]
public sealed class VbNetClassTests {

  /// <summary>Interfaces that extend one another, properties of them, an abstract implementation, and a class of the module that is an exception.</summary>
  internal const string Contracts = """
    public interface INamed { int Name { get; } }
    public interface IShape : INamed { int Area(int scale); int Scale { get; set; } }
    public interface IOther { int Area(int scale); }
    public abstract class Base : IShape {
      private int _scale = 1;
      private readonly int _name;
      protected Base(int name) { this._name = name; }
      public int Name { get { return this._name; } }
      public int Scale { get { return this._scale; } set { this._scale = value; } }
      public abstract int Area(int scale);
    }
    public class Box : Base, IOther { private readonly int _edge; public Box(int edge) : base(1) { this._edge = edge; } public override int Area(int scale) => this._edge * this._edge * scale * this.Scale; }
    public class Dot : IShape { public int Name { get { return 2; } } public int Scale { get { return 0; } set { } } public int Area(int scale) => 0; }
    public class Broken : System.Exception { public int Code; public Broken(string text, int code) : base(text) { this.Code = code; } }
    public sealed class Torn : Broken { public Torn() : base("torn", 9) { } }
    public static class Contract {
      static IShape Make(int which) { if (which == 0) return new Box(3); if (which == 1) return new Dot(); return null; }
      public static int Area(int which) { var s = Make(which); s.Scale = s.Scale + 1; return s.Area(10) + s.Name; }
      public static int Named(int which) { INamed n = Make(which); return n.Name; }
      public static bool Is(int which) => Make(which) is Box;
      public static int Other(int which) { var o = Make(which) as IOther; return o == null ? -1 : o.Area(2); }
      static int Fail(int which) { if (which == 0) throw new Broken("broken", 4); if (which == 1) throw new Torn(); return which; }
      public static int Caught(int which) { try { return Fail(which); } catch (Torn) { return -9; } catch (Broken b) { return b.Code * 100 + b.Message.Length; } }
    }
    """;

  private static readonly IReadOnlyList<PrototypeCall> _contractCalls = [
    .. from name in new[] { "Area", "Named", "Is", "Other", "Caught" } from which in Enumerable.Range(0, 3) select new PrototypeCall(name, [which])
  ];

  /// <summary>Names that meet in Visual Basic: apart by case or a leading underscore, keywords, members of <c>Object</c>, and members named as functions, variables and types of the module.</summary>
  private const string Clashes = """
    public class Meter {
      private int _value; public int VALUE; public int Next; private int next; public int Twice;
      public Meter(int value) { this._value = value; this.VALUE = value + 1; this.Next = value + 2; this.next = value + 3; this.Twice = 5; }
      public int Value { get { return this._value; } }
      public int Finalize(int x) => x + this.next;
      public int End() => S.Twice(this._value) + this.Twice;
      public int Item(int item) { var end = item; var Item = end + 1; return Item; }
      public int Meters() => S.Count + this.VALUE;
    }
    public static class S {
      internal static int Count = 40;
      internal static int Twice(int x) => 2 * x;
      public static int F(int v) { var m = new Meter(v); return ((((m.Value * 10 + m.VALUE) * 10 + m.Next) * 10 + m.Finalize(1)) * 100 + m.End()) * 100 + m.Item(3) + m.Meters(); }
    }
    """;

  private static void Compare(IrModule module, IEnumerable<PrototypeCall> calls) {
    var translation = VbNetFixtures.Translate(module);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    var assembly = VbNetFixtures.Load(translation.Source!);
    Assert.Multiple(() => {
      foreach (var call in calls)
        Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, call.Method), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call}\n{translation.Source}");
    });
  }

  private static IrModule Imported(string script) {
    var result = JavaScriptFrontend.Import("script.mjs", script);
    return result.Module ?? throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
  }

  private static string Emitted(string source, string profile = "vbnet/vb16.9") {
    var translation = VbNetFixtures.Translate(PrototypeFixture.Import("S.cs", source), VisualBasicProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return translation.Source!;
  }

  private static readonly Lazy<string> _hierarchy = new(() => Emitted(GoClassCases.Source));

  private static readonly Lazy<string> _contracts = new(() => Emitted(Contracts));

  [Test]
  public void AHierarchy_ComputesWhatTheInterpreterComputes() => Compare(PrototypeFixture.Import("Hierarchy.cs", GoClassCases.Source), GoClassCases.Calls);

  [Test]
  public void TestsAndCasts_ComputeWhatTheInterpreterComputes() => Compare(PrototypeFixture.Import("Casts.cs", GoClassCases.Casts), GoClassCases.CastCalls);

  [Test]
  public void InterfacesAndExceptions_ComputeWhatTheInterpreterComputes() => Compare(PrototypeFixture.Import("Contract.cs", Contracts), _contractCalls);

  [Test]
  public void NamesThatClash_StayApart() => Compare(PrototypeFixture.Import("S.cs", Clashes), [new("F", [1]), new("F", [7])]);

  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.NetAll)), Category("Slow")]
  public void Classes_CompileForEveryProfile(VisualBasicProfile profile) {
    foreach (var source in new[] { GoClassCases.Source, GoClassCases.Casts, Contracts, Clashes })
      Assert.That(VbNetFixtures.Complaints(Emitted(source, profile.Name), profile), Is.Empty);
  }

  // The forms of the lowering table.
  [TestCase("Public MustInherit Class Account\n", TestName = "Visual Basic class: abstract")]
  [TestCase("Public Class Savings\n        Inherits Account\n", TestName = "Visual Basic class: with a derived class and a base")]
  [TestCase("Public NotInheritable Class Bonus\n        Inherits Savings\n", TestName = "Visual Basic class: a leaf")]
  [TestCase("Private _balance As Integer\n", TestName = "Visual Basic class: a private field keeps its underscore")]
  [TestCase("Public Shared Made As Integer = 0\n", TestName = "Visual Basic class: a static field")]
  [TestCase("Protected Sub New(ByVal balance As Integer)\n", TestName = "Visual Basic class: a constructor")]
  [TestCase("MyBase.New(balance)\n", TestName = "Visual Basic class: the constructor of the base")]
  [TestCase("Me.New(balance, 12)\n", TestName = "Visual Basic class: a chained constructor")]
  [TestCase("Public Property Balance As Integer\n            Get\n                Return Me._balance\n            End Get\n            Set(ByVal value As Integer)\n                Me._balance = value\n            End Set\n        End Property\n", TestName = "Visual Basic class: accessors")]
  [TestCase("Public MustOverride Function Fee(ByVal amount As Integer) As Integer\n", TestName = "Visual Basic class: an abstract method")]
  [TestCase("Public Overridable Function Kind() As Integer\n", TestName = "Visual Basic class: a virtual method")]
  [TestCase("Public Overrides Function Kind() As Integer\n            Return MyBase.Kind() * 10 + 2\n", TestName = "Visual Basic class: an override calls its base")]
  [TestCase("Public Sub Touch(ByVal digit As Integer)\n", TestName = "Visual Basic class: a method without a result")]
  [TestCase("Public Shared Function Add(ByVal digit As Integer) As Integer\n", TestName = "Visual Basic class: a static method")]
  public void TheHierarchy_Contains(string form) => Assert.That(_hierarchy.Value, Does.Contain(form));

  [TestCase("Public Interface IShape\n        Inherits INamed\n        Function Area(ByVal scale As Integer) As Integer\n        Property Scale As Integer\n    End Interface\n", TestName = "Visual Basic interface: its members")]
  [TestCase("ReadOnly Property Name As Integer\n", TestName = "Visual Basic interface: a property without a setter")]
  [TestCase("Implements IShape\n", TestName = "Visual Basic interface: named by a class")]
  [TestCase("Public MustOverride Function Area(ByVal scale As Integer) As Integer Implements IShape.Area\n", TestName = "Visual Basic interface: an abstract implementation")]
  [TestCase("Public Overrides Function Area(ByVal scale As Integer) As Integer Implements IOther.Area\n", TestName = "Visual Basic interface: an override implements another one")]
  [TestCase("Implements IShape.Scale\n", TestName = "Visual Basic interface: a property implements one")]
  [TestCase("Public Class Broken\n        Inherits System.Exception\n", TestName = "Visual Basic interface: a class of an exception")]
  [TestCase("Catch b As Broken\n", TestName = "Visual Basic interface: a class of the module caught")]
  public void TheContracts_Contain(string form) => Assert.That(_contracts.Value, Does.Contain(form));

  /// <summary>Test design 7: an auto-property and a read-only one, in the first version that has it and in the one below.</summary>
  [TestCase("vbnet/vb9", "Get\n                Return Me._Count", "Private ReadOnly _Id As Integer")]
  [TestCase("vbnet/vb10", "Public Property Count As Integer\n", "Private ReadOnly _Id As Integer")]
  [TestCase("vbnet/vb12", "Public Property Count As Integer\n", "Private ReadOnly _Id As Integer")]
  [TestCase("vbnet/vb14", "Public Property Count As Integer\n", "Public ReadOnly Property Id As Integer\n")]
  public void AnAutoProperty_FollowsTheLanguageVersion(string profile, string writable, string readOnly) {
    const string source = "public class P { public int Count { get; set; } public int Id { get; } public P(int id) { this.Id = id; } } public static class S { public static int F(int x) { var p = new P(x); p.Count = 3; p.Count += p.Id; return p.Count; } }";
    var text = Emitted(source, profile);
    Assert.That(text, Does.Contain(writable).And.Contain(readOnly));
    Assert.That(VbNetFixtures.Complaints(text, VisualBasicProfile.Parse(profile)), Is.Empty, text);
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(text, VisualBasicProfile.Parse(profile)), "F").Invoke(null, [4]), Is.EqualTo(7));
  }

  /// <summary>Overloads and constructors that overload, chosen by a null, which only its type tells apart, and a sealed override.</summary>
  [Test]
  public void Overloads_AreSelectedAsTheSourceSelectsThem() {
    var module = PrototypeFixture.Import("S.cs", "public class O { } public class A { public int Made; public A(O o) { this.Made = 1; } public A(A a) { this.Made = 2; } public int M(O o) => 1; public int M(A a) => 2; public int M(int x) => x; public virtual int V() => 5; } "
      + "public class B : A { public B(A a) : base(a) { } public sealed override int V() => 6; } public class C : B { public C() : base(null) { } } "
      + "public static class S { public static int V(int x) { var c = new C(); return (c.V() * 10 + c.Made) * 10 + c.M(x); } }");
    var (o, a) = (IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == "O")), IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == "A")));
    IrFunction Of(IrType type) {
      var (made, method) = (a.ClassType!.Constructors.Single(constructor => TakenBy(constructor.Function) == type), a.ClassType.Methods.Single(method => method.Name == "M" && TakenBy(method.Function) == type));
      return new("Of" + type.ClassType!.Name, true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrMethodCall(IrType.I32, method, new IrNew(a, made, [new IrNull(type)]), [new IrNull(type)]))]));
    }

    IrType TakenBy(string name) => module.Functions.Single(function => function.Name == name).Parameters[1].Type;
    module = module with { Functions = [.. module.Functions, Of(o), Of(a)] };
    Compare(module, [new("V", [3]), new("OfO", []), new("OfA", [])]);
    Assert.That(VbNetFixtures.Translate(module).Source, Does.Contain("Public NotOverridable Overrides Function V() As Integer").And.Contain("New A(DirectCast(Nothing, O)).M(DirectCast(Nothing, O))"));
  }

  /// <summary>Who may name what: an internal class, a shared field named like a keyword and <c>IDisposable</c>.</summary>
  [Test]
  public void VisibilityAndDisposal_AreWritten() {
    var module = PrototypeFixture.Import("S.cs", "internal class Cell : System.IDisposable { private static int _open; internal static readonly int Step = 3; internal int X; internal Cell() { _open += Step; } public void Dispose() { --_open; } "
      + "internal static int Read() => _open; } "
      + "public static class S { static void Close(System.IDisposable d) { d.Dispose(); } public static int F(int x) { var c = new Cell(); c.X = x; Close(c); var before = Cell.Read(); c.Dispose(); return (before * 10 + Cell.Read()) * 10 + c.X; } }");
    Compare(module, [new("F", [4])]);
    Assert.That(VbNetFixtures.Translate(module).Source, Does.Contain("Friend NotInheritable Class Cell\n        Implements System.IDisposable\n").And.Contain(" Shared _open As Integer = 0")
      .And.Contain(" Shared [Step] As Integer = 3").And.Contain("Public Sub Dispose() Implements System.IDisposable.Dispose").And.Contain("Friend X As Integer"));
  }

  /// <summary>A private shared field is the assembly's where a function or a global outside its class names it, and a getter called for its effect is evaluated.</summary>
  [TestCase(0, "Private Shared")]
  [TestCase(1, "Friend Shared")]
  [TestCase(2, "Friend Shared")]
  [TestCase(3, "Friend Shared")]
  public void APrivateSharedField_IsSeenWhereItIsNamed(int use, string modifiers) {
    var type = new IrClassType("C");
    var global = new IrGlobal("C.open", IrType.I32, new IrConst(IrType.I32, 4)) { Visibility = IrVisibility.Private };
    var other = new IrGlobal("copy", IrType.I32, use == 1 ? new IrGlobalRef(global) : new IrConst(IrType.I32, 1));
    var (self, held) = (new IrLocal("this", IrType.Object(type)), new IrLocal("held", IrType.Object(type)));
    var getter = new IrFunction("C.get_P", false, IrType.I32, [self], [], new IrBlock([new IrGlobalAssign(global, new IrBinary(IrBinaryOp.Add, new IrGlobalRef(global), new IrConst(IrType.I32, 1))), new IrReturn(new IrGlobalRef(global))]));
    var constructor = new IrFunction("C.C", false, IrType.Void, [self], [], new IrBlock([]));
    var method = new IrMethod("P", getter.Name, false) { Kind = IrMethodKind.Getter };
    type.Define([]);
    type.DefineMembers([new IrConstructor(constructor.Name)], [method], [new IrProperty("P", IrType.I32) { Getter = method }], [global]);
    var read = new IrMethodCall(IrType.I32, method, new IrLocalRef(held), []);
    IrStmt[] outside = use == 3 ? [new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([new IrGlobalAssign(global, new IrConst(IrType.I32, 10))]), null)] : [];
    var function = new IrFunction("F", true, IrType.I32, [], [held], new IrBlock([
      new IrDeclare(held, new IrNew(IrType.Object(type), type.Constructors[0], [])), .. outside, new IrExprStmt(read), new IrReturn(use == 2 ? new IrGlobalRef(global) : read)
    ]));
    var module = new IrModule("M", [getter, constructor, function]) { Types = [type], Globals = [global, other] };
    var text = VisualBasicEmitter.Emit(module, VisualBasicProfile.VbNetLatest).Single(file => file.Path == "M.vb").Content;
    Assert.That(text, Does.Contain(modifiers + " open As Integer = 4").And.Contain("PlyDiscard(held.P)"));
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(text), "F").Invoke(null, []), Is.EqualTo(use == 2 ? 5 : use == 3 ? 12 : 6));
  }

  /// <summary>A method declared again with other parameters beside the one of the base class (#2371).</summary>
  [Test]
  public void AMethodBesideOneOfItsBase_Overloads()
    => Assert.That(VbNetFixtures.Translate(Imported(Script)).Source, Does.Contain("Public Overloads Function mix(ByVal a As Double, ByVal b As Double) As Double"));

  /// <summary>An object made or a member called where a statement stands, on a receiver a Visual Basic statement cannot begin with.</summary>
  [Test]
  public void AStatementOnAnyReceiver_Compiles()
    => Compare(PrototypeFixture.Import("S.cs", "public class A { public static int Made; public int X; public A() { ++Made; } public void Up() { Made += 10; } public int Get { get { Made += 100; return 1; } } public int Set { set { Made += value; } } } "
      + "public static class S { static A Pick(bool b) { if (b) return new A(); return null; } public static int F(bool b) { new A(); new A().Up(); (b ? new A() : Pick(true)).Up(); (b ? new A() : Pick(true)).X = 3; (b ? new A() : Pick(true)).Set = 1000; var u = Pick(true).Get; return A.Made; } }"),
      [new("F", [true])]);

  /// <summary>Two arms of two classes are cast to their base, which Option Strict does not infer.</summary>
  [Test]
  public void AConditionalOfTwoClasses_HasTheirBase() {
    var module = PrototypeFixture.Import("S.cs", "public class A { public virtual int M() => 0; } public class B : A { public override int M() => 1; } public class C : A { public override int M() => 2; } public static class S { public static int F(bool b) { return 0; } }");
    IrType Of(string name) => IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == name));
    IrNew New(string name) => new(Of(name), Of(name).ClassType!.Constructors[0], []);
    var flag = new IrLocal("b", IrType.Bool);
    var method = Of("A").ClassType!.Methods.Single();
    var choice = new IrConditional(new IrLocalRef(flag), new IrCast(Of("A"), New("B")), new IrCast(Of("A"), New("C")));
    module = module with { Functions = [.. module.Functions.Where(function => function.Name != "F"), new IrFunction("F", true, IrType.I32, [flag], [], new IrBlock([new IrReturn(new IrMethodCall(IrType.I32, method, choice, []) { Kind = IrMethodCallKind.Virtual })]))] };
    Compare(module, [new("F", [true]), new("F", [false])]);
  }

  /// <summary>A record class compares by value, null-safe, a record in it by the same equality.</summary>
  [Test]
  public void ARecordClass_ComparesByValue()
    => Compare(PrototypeFixture.Import("S.cs", "public record Pair(int A, bool B); public record Two(Pair P, double D); public static class S { static Two Make(int k) { if (k == 0) return null; if (k == 1) return new Two(null, 1); return new Two(new Pair(k / 2, k > 4), 1); } "
      + "public static bool F(int a, int b) => Make(a) == Make(b); }"),
      from a in Enumerable.Range(0, 7) from b in Enumerable.Range(0, 7) select new PrototypeCall("F", [a, b]));

  /// <summary>A constructor that skips its bases leaves their fields at their defaults (#1388).</summary>
  [Test]
  public void AConstructorThatSkipsItsBase_RunsNone() {
    var module = PrototypeFixture.Import("S.cs", "public class A { public int X = 7; } public class B : A { public int Y = 5; } public class C : B { public int Z; public C() { this.Z = 1; } } public static class S { public static int F() { var c = new C(); return c.X * 100 + c.Y * 10 + c.Z; } }");
    var c = module.Types.OfType<IrClassType>().Single(type => type.Name == "C");
    var skipping = new IrClassType("C") { IsSealed = true };
    skipping.Define(c.Fields);
    skipping.Inherit(c.Base, []);
    var constructor = c.Constructors[0] with { SkipsBase = true };
    skipping.DefineMembers([constructor], [], [], []);
    var self = new IrLocal("this", IrType.Object(skipping));
    var held = new IrLocal("c", IrType.Object(skipping));
    IrExpr Read(string name) => new IrFieldLoad(new IrLocalRef(held), skipping.AllFields.Single(field => field.Name == name));
    module = module with {
      Types = [.. module.Types.Where(type => type != c), skipping],
      Functions = [.. module.Functions.Where(function => function.Name != constructor.Function && function.Name != "F"),
        new IrFunction(constructor.Function, false, IrType.Void, [self], [], new IrBlock([new IrFieldStore(new IrLocalRef(self), skipping.Fields[0], new IrConst(IrType.I32, 1))])),
        new IrFunction("F", true, IrType.I32, [], [held], new IrBlock([new IrDeclare(held, new IrNew(IrType.Object(skipping), constructor, [])),
          new IrReturn(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Add, Read("X"), Read("Y")), Read("Z")))]))]
    };
    Compare(module, [new("F", [])]);
    Assert.That(VbNetFixtures.Translate(module).Source, Does.Contain("MyBase.New(DirectCast(Nothing, PlyUninitialized))").And.Contain("Protected Sub New(ByVal uninitialized As PlyUninitialized)"));
  }

  /// <summary>What a class cannot carry is refused by its name.</summary>
  [Test]
  public void AClassOfALibraryClassDotNetLacks_IsRefused() {
    var type = new IrClassType("Failed");
    type.Define([]);
    type.Inherit(IrExceptionClass.AssertionException, []);
    type.DefineMembers([], [], [], []);
    var module = new IrModule("M", []) { Types = [type] };
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest).Select(problem => problem.ToString()), Has.Some.Contains("PLY2656").And.Some.Contains("AssertionException"));
  }

  /// <summary>
  /// What JavaScript's classes have and C#'s here have not: accessors a derived class overrides, a setter
  /// of another type than its getter, a method declared again with other parameters, names apart by an
  /// underscore, and shared fields the module fills. The expected values are node's.
  /// </summary>
  private const string Script = """
    class Base {
      constructor() { this._size = 1; /** @type {uint8[]} */ this._key = null; this._total = 0; this._reads = 0; }
      get size() { return this._size; }
      set size(value) { this._size = value; }
      get key() { return this._key; }
      /** @param {uint8[]} bytes */
      set key(bytes) { this._key = bytes; }
      twice() { return this.size * 2; }
      mix(a) { return a + 1; }
      get total() { this._reads = this._reads + 1; return this._total; }
      /** @param {float64[]} values */
      set total(values) { this._total = values.length; }
    }
    class Wide extends Base {
      constructor() { super(); this.steps = 0; }
      get size() { return super.size + 100; }
      set size(value) { this.steps = this.steps + 1; this._size = value; }
      mix(a, b) { return a * b; }
    }
    class Count { constructor(n) { this.n = n; } }
    Count.first = new Count(7);
    /** @param {float64} v @returns {float64} */
    export function sizes(v) { const w = new Wide(); w.size = v; w.size = w.size + 1; const b = new Base(); b.size = v; return w.twice() * 100 + b.twice() * 10 + w.steps; }
    /** @param {float64} v @returns {float64} */
    export function mixed(v) { const w = new Wide(); return w.mix(v, 10); }
    /** @param {float64} v @returns {float64} */
    export function shared(v) { Count.first.n = Count.first.n + v; return Count.first.n; }
    /** @param {float64[]} v @returns {float64} */
    export function apart(v) { const b = new Base(); b.total = v; return b.total * 10 + b._reads; }
    /** @param {uint8[]} v @returns {float64} */
    export function keys(v) { const w = new Wide(); w.key = v; const first = w.key[0]; w.key = null; return w.key === null ? first + 1000 : 0; }
    """;

  [TestCase("sizes", 3.0, 40862.0)]
  [TestCase("mixed", 3.0, 30.0)]
  [TestCase("shared", 5.0, 12.0)]
  [TestCase("apart", new double[] { 1, 2, 3 }, 31.0)]
  [TestCase("keys", new byte[] { 9, 2 }, 1009.0)]
  public void TheClassesOfAScript_ComputeWhatNodeComputes(string function, object argument, double expected) {
    var module = Imported(Script);
    var translation = VbNetFixtures.Translate(module);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(translation.Source!), function).Invoke(null, [argument]), Is.EqualTo(expected), translation.Source);
  }

  /// <summary>A number made a big integer, which .NET Framework 3.5 lacks, is refused by name instead of asking for a helper of no type.</summary>
  [TestCase(IrConversion.Trap)]
  [TestCase(IrConversion.Saturate)]
  public void AConversionToATypeWithoutAForm_IsRefused(IrConversion contract) {
    var x = new IrLocal("x", IrType.F64);
    var function = new IrFunction("F", true, IrType.BigInt, [x], [], new IrBlock([new IrReturn(new IrConvert(IrType.BigInt, new IrLocalRef(x)) { Contract = contract })]));
    Assert.That(VisualBasicEmitter.Check(new IrModule("M", [function]), VisualBasicProfile.Parse("vbnet/vb16.9/net3.5")).Select(problem => problem.Code), Is.Not.Empty.And.All.StartsWith("PLY"));
  }

}
