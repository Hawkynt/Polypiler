using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// O0334 in the PowerBASIC backend (#2832): the fields no code reads go with the stores into them and the
/// objects only they held, as Cipher's metadata does - a year that may be <c>null</c>, an emoji, a list of
/// links. Test design 1: fields read, written through another reference, written in a lambda and written
/// with a value that does something stay; 2: nothing to remove leaves the module as it is.
/// </summary>
[TestFixture]
public sealed class PowerBasicUnreadFieldsTests {

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("fields.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  private static string Translated(string source) {
    var translated = PowerBasicFixtures.Translate(Imported(source));
    Assert.That(translated.Problems, Is.Empty, string.Join("\n", translated.Problems));
    return translated.Files!.Single().Content;
  }

  private const string Metadata = """
    const SIZES = [8, 16];
    class Link {
      constructor(text, uri) { this.text = text; this.uri = uri; }
    }
    class Base {
      constructor() { this.year = null; this.link = null; this.name = ''; }
    }
    class Algorithm extends Base {
      constructor() {
        super();
        this.name = 'XOR';
        this.year = 1960;
        this.icon = '\u2714\uFE0F';
        this.links = [new Link('Wikipedia', 'https://en.wikipedia.org/')];
        this.link = new Link('a', 'b');
        this.sizes = SIZES;
        this.size = 8;
      }
      Size() { return this.size + this.name.length; }
    }
    export function size() { const algorithm = new Algorithm(); return algorithm.Size(); }
    """;

  [Test]
  public void FieldsNothingReads_GoWithTheirValues_AndTheObjectsOnlyTheyHeld() {
    var text = Translated(Metadata);
    Assert.That(text, Does.Contain("size").And.Contain("\"XOR\""));
    Assert.That(text, Does.Not.Contain("year").And.Not.Contain("icon").And.Not.Contain("links").And.Not.Contain("Wikipedia").And.Not.Contain("sizes"));
    Assert.That(text, Does.Not.Contain("PlyNewLink").And.Not.Contain("CALL LinkCtor"), "a Link is made only for fields nothing reads");
  }

  [Test]
  public void FieldThatIsRead_WrittenElsewhere_WrittenInALambda_OrWrittenWithAnEffect_Stays() {
    var module = Imported("""
      class Box {
        constructor(n) { this.kept = n; this.other = 0; this.late = 0; this.made = 0; }
        Kept() { return this.kept; }
      }
      let calls = 0;
      function made() { calls = calls + 1; return calls; }
      /** @param {Box} box */
      function fill(box) { box.other = 2; }
      /** @param {Box} box */
      function later(box) { const f = () => { box.late = 3; }; f(); }
      export function make() { const box = new Box(1); box.made = made(); fill(box); later(box); return box.Kept() + calls; }
      """);
    var kept = PowerBasicUnreadFields.Run(module);
    var stores = kept.Functions.SelectMany(function => PowerBasicUnreadFields.Stores(function.Body, false)).Select(store => store.Store.Field.Name).ToHashSet();
    Assert.That(stores, Is.SupersetOf(new[] { "kept", "other", "late", "made" }));
  }

  [Test]
  public void StoreWithAnEffect_LeavesTheEffect() {
    var module = Imported("""
      let calls = 0;
      function count() { calls = calls + 1; return calls; }
      class Box {
        constructor() { this.unread = count(); }
      }
      export function make() { const box = new Box(); return calls; }
      """);
    var run = PowerBasicUnreadFields.Run(module);
    var constructor = run.Functions.Single(function => function.Name.Contains("ctor", System.StringComparison.OrdinalIgnoreCase) || function.Name.Contains("Box", System.StringComparison.Ordinal) && function.Parameters.Count == 1);
    Assert.That(PowerBasicUnreadFields.Stores(constructor.Body, false), Is.Empty);
    Assert.That(IrTree.Nodes(constructor.Body).OfType<IrCall>().Select(call => call.Function), Has.Member("count"));
  }

  [Test]
  public void ObjectWhoseFieldsAreRead_GoesWhenTheFieldThatHoldsItGoes_UnlessItsConstructorDoesSomething() {
    var source = """
      let calls = 0;
      function count() { calls = calls + 1; return calls; }
      class Kind {
        constructor(name, icon) { this.name = name; this.icon = icon; }
      }
      class Counted {
        constructor() { this.name = 'c'; count(); }
      }
      class Algorithm {
        constructor() {
          this.name = 'XOR';
          this.category = new Kind('Checksum', '\u2714\uFE0F');
          this.counted = new Counted();
        }
      }
      export function name() { const algorithm = new Algorithm(); return algorithm.name.length + calls; }
      """;
    var run = PowerBasicUnreadFields.Run(Imported(source));
    var made = run.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrNew>().Select(created => created.Type.ToString()).ToList();
    Assert.That(made.Any(type => type.Contains("Kind", System.StringComparison.Ordinal)), Is.False, string.Join(", ", made));
    Assert.That(made.Any(type => type.Contains("Counted", System.StringComparison.Ordinal)), Is.True, string.Join(", ", made));
    Assert.That(Translated(source), Does.Not.Contain("Checksum"));
  }

  [Test]
  public void StoresInBranchesAndBlocks_GoToo_AndAConstructorThatReturnsEarlyStaysInert() {
    var module = Imported("""
      class Empty {
        constructor(flag) { this.mark = 0; if (flag) { return; } }
      }
      class Holder {
        constructor() { this.seen = new Empty(false); }
      }
      class Box {
        constructor(flag, other) {
          other.seen = new Empty(flag);
          if (flag) { this.unread = 1; } else { { this.unread = 2; } }
          this.kept = 0;
        }
      }
      export function make(flag) { const other = new Holder(); const box = new Box(flag, other); return box.kept; }
      """);
    var run = PowerBasicUnreadFields.Run(module);
    var stored = run.Functions.SelectMany(function => PowerBasicUnreadFields.Stores(function.Body, false)).Select(store => store.Store.Field.Name).ToList();
    Assert.That(stored, Does.Not.Contain("unread").And.Contain("seen").And.Contain("kept"), string.Join(", ", stored));
  }

  [Test]
  public void StoreInANestedBlock_Goes_AndAnExplicitReturnLeavesAConstructorInert() {
    var module = Imported("""
      class Link {
        constructor(text) { this.text = text; }
      }
      class Box {
        constructor() { this.link = new Link('a'); this.kept = 1; }
      }
      export function make() { const box = new Box(); return box.kept; }
      """);
    IrFunction Wrapped(IrFunction function) => function.Parameters.Count == 2 || function.Name.Contains("Link", System.StringComparison.Ordinal)
      ? function with { Body = new IrBlock([.. function.Body.Statements, new IrReturn(null)]) }
      : function.Name.Contains("Box", System.StringComparison.Ordinal) ? function with { Body = new IrBlock([new IrBlock(function.Body.Statements)]) } : function;
    var run = PowerBasicUnreadFields.Run(module with { Functions = [.. module.Functions.Select(Wrapped)] });
    var stored = run.Functions.SelectMany(function => PowerBasicUnreadFields.Stores(function.Body, false)).Select(store => store.Store.Field.Name).ToList();
    Assert.That(stored, Does.Not.Contain("link").And.Contain("kept"), string.Join(", ", stored));
    Assert.That(run.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrNew>(), Has.None.Matches<IrNew>(created => created.Constructor.Function.Contains("Link", System.StringComparison.Ordinal)));
  }

  [Test]
  public void ObjectMadeAndDropped_LeavesOnlyTheEffectsOfItsArguments() {
    var module = Imported("""
      let calls = 0;
      function count() { calls = calls + 1; return 'x'; }
      class Link {
        constructor(text) { this.text = text; }
      }
      export function make() { const first = new Link(count()); const second = new Link('a'); return calls; }
      """);
    // The frontend refuses an object made as a statement; the IR holds one once a declaration goes.
    IrFunction Dropped(IrFunction function) => function.Name != "make" ? function : function with {
      Body = new IrBlock([.. function.Body.Statements.Select(statement => statement is IrDeclare { Initializer: IrNew created } ? new IrExprStmt(created) : statement)])
    };
    var make = PowerBasicUnreadFields.Run(module with { Functions = [.. module.Functions.Select(Dropped)] }).Functions.Single(function => function.Name == "make");
    Assert.That(IrTree.Nodes(make.Body).OfType<IrNew>(), Is.Empty);
    Assert.That(IrTree.Nodes(make.Body).OfType<IrCall>().Select(call => call.Function), Is.EqualTo(new[] { "count" }));
  }

  /// <summary>#2832: a field nothing has set yet holds <c>null</c>, and its length traps, where the module tells <c>null</c> from an empty text.</summary>
  [Test]
  public void StringFieldThatMayBeNull_StartsAsNull_AndIsCheckedWhereItIsUsed() {
    var text = Translated("""
      class Box {
        constructor(flag) { this.name = null; if (flag) this.name = 'abc'; }
        /** @returns {string} */
        Name() { return this.name; }
      }
      export function length(flag) { const box = new Box(flag); return box.Name().length; }
      """);
    Assert.That(text, Does.Match(@"LEN\(PlyNotNull\$\(BoxName\w*\$\(\w+\)\)\)"));
    Assert.That(text, Does.Match(@"PlyStrBoxname\w*\(PlyTopBox\) = CHR\$\(0, 110, 117, 108, 108, 0\)"));
  }

  [Test]
  public void ModuleWithoutFieldsToRemove_IsTheSame() {
    var module = Imported("export function f(a) { return a + 1; }\n");
    Assert.That(PowerBasicUnreadFields.Run(module), Is.SameAs(module));
    Assert.That(() => PowerBasicUnreadFields.Run(null!), Throws.ArgumentNullException);
  }

  [TestCase(true)]
  [TestCase(false)]
  public void Inert_AreTheValuesWhoseEvaluationOnlyMakesThem(bool known) {
    var constructors = known ? new System.Collections.Generic.HashSet<string> { "C.ctor" } : [];
    var made = new IrCall("C.ctor", IrType.Void, [new IrStrConst("s")]);
    Assert.That(PowerBasicUnreadFields.Inert(made, constructors), Is.EqualTo(known));
    Assert.That(PowerBasicUnreadFields.Inert(new IrSome(new IrConst(IrType.I32, 1)), constructors), Is.True);
    Assert.That(PowerBasicUnreadFields.Inert(new IrNone(IrType.Optional(IrType.I32)), constructors), Is.True);
    var list = IrType.List(IrType.I32);
    var array = new IrLocal("array", IrType.Array(IrType.I32));
    var copy = new IrCollection(IrCollectionOp.ListFromArray, list, [new IrLocalRef(array)]);
    Assert.That(PowerBasicUnreadFields.Inert(copy, constructors), Is.False, "a list of an array that is null traps");
    Assert.That(PowerBasicUnreadFields.Effects(copy, constructors), Is.EqualTo(new IrExpr[] { copy }));
    Assert.That(PowerBasicUnreadFields.Inert(new IrCollection(IrCollectionOp.ListFromArray, list, [new IrIntrinsic(IrIntrinsicOp.ArrayOf, array.Type, [new IrConst(IrType.I32, 1)])]), constructors), Is.True);
    Assert.That(PowerBasicUnreadFields.Inert(new IrBinary(IrBinaryOp.Add, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 2)), constructors), Is.False);
  }

  [Test]
  public void Effects_AreTheCallsInsideLiteralsAndEmptyConstructors_InOrder() {
    var inert = new System.Collections.Generic.HashSet<string> { "C.ctor" };
    var first = new IrCall("f", IrType.I32, []);
    var second = new IrCall("g", IrType.I32, []);
    var list = new IrCollection(IrCollectionOp.ListOf, IrType.I32, [new IrCall("C.ctor", IrType.Void, [first, new IrConst(IrType.I32, 1)]), new IrSome(second)]);
    Assert.That(PowerBasicUnreadFields.Effects(list, inert), Is.EqualTo(new IrExpr[] { first, second }));
    Assert.That(PowerBasicUnreadFields.Effects(new IrConst(IrType.I32, 1), inert), Is.Empty);
    Assert.That(PowerBasicUnreadFields.Effects(first, inert), Is.EqualTo(new IrExpr[] { first }));
    var array = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [second]);
    Assert.That(PowerBasicUnreadFields.Effects(array, inert), Is.EqualTo(new IrExpr[] { second }));
  }

}
