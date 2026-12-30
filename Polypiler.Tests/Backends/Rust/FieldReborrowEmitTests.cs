using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An operand the IR binds to a field's array because it reads it twice (#2478), in the shape of VMPC's keystream
/// step: where the function touches the field otherwise, the bound variable is the field, its cell borrowed where
/// each use stands.
/// </summary>
[TestFixture]
public sealed class FieldReborrowEmitTests {

  private const string Source = """
    const OpCodes = {
      /** @param {number} value @returns {uint8} */
      ToByte(value) { return value & 0xFF; }
    };
    class V {
      constructor() { /** @type {uint8[]} */ this.P = [3, 0, 2, 1]; /** @type {uint8} */ this.n = 0; /** @type {uint8} */ this.s = 0; }
      /** @returns {number} */
      step() {
        const pn = this.P[OpCodes.ToByte(this.n) & 3];
        this.s = this.P[OpCodes.ToByte(this.s + pn) & 3];
        const ps = this.P[OpCodes.ToByte(this.s) & 3];
        const z = this.P[OpCodes.ToByte(this.P[OpCodes.ToByte(ps) & 3] + 1) & 3];
        this.P[OpCodes.ToByte(this.n) & 3] = ps;
        this.P[OpCodes.ToByte(this.s) & 3] = pn;
        this.n = OpCodes.ToByte(this.n + 1) & 3;
        return z;
      }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const v = new V(); const w = v; let r = 0; for (let i = 0; i < k; ++i) r = r * 4 + (i % 2 == 0 ? v : w).step(); return r; }
    """;

  [Test]
  public void AnOperandBoundToAFieldThatIsTouchedOtherwise_IsTheField() {
    var module = JavaScriptFrontend.Import("vmpc.mjs", Source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("let pn: u8 = self.p.borrow()[(i32::from(to_byte(self.n.get() as f64)) & 3) as usize];"));
    Assert.That(text, Does.Contain("self.p.borrow()[t3 as usize] as f64"));
  }

  /// <summary>Shapes of RadioGatun, CTW and LZRLE (#2516): a field stored twice in one statement, an object given another before its field is named, a plain struct's field read by a call in an index.</summary>
  private const string Shapes = """
    class F {
      constructor() { /** @type {int32[]} */ this.counts = new Int32Array(4); /** @type {int32[]} */ this.n = new Int32Array(8); }
      /** @param {int32} c @param {int32} v */
      twice(c, v) { this.n[c] = this.n[c + 4] = v; }
    }
    class H {
      constructor() { /** @type {int32[]} */ this.prev = new Int32Array(8); }
      /** @param {int32} p @returns {int32} */
      at(p) { return p & (this.prev.length - 1); }
      /** @param {int32} p @returns {int32} */
      chain(p) { this.prev[this.at(p)] = p; return this.prev[this.at(p + 9)]; }
    }
    /** @param {F} a @param {F} b @param {int32} k @returns {int32} */
    function bump(a, b, k) {
      let f = a;
      if (k > 2) f = b;
      f.counts[k & 3] = f.counts[k & 3] + 1;
      return f.counts[k & 3];
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const a = new F(); const b = new F(); const h = new H();
      let r = 0;
      for (let i = 0; i < k; ++i) { r = r * 3 + bump(a, b, i) + h.chain(i); a.twice(i & 3, i + 1); }
      return r + a.n[0] + a.n[5] * 7 + b.counts[3] * 11;
    }
    """;

  [Test]
  public void AFieldStoredTwiceInOneStatement_IsTheFieldBothTimes() {
    var module = JavaScriptFrontend.Import("shapes.mjs", Shapes).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("self.n.borrow_mut()[index] = t3;"));
    Assert.That(text, Does.Contain("self.n.borrow_mut()[c as usize] = t4;"));
  }

  [Test]
  public void AnObjectGivenAnotherBeforeItsFieldIsNamed_IsReadWhereItStands() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("shapes.mjs", Shapes).Module!));
    Assert.That(text, Does.Contain("f.counts.borrow_mut()[t2 as usize] = t3;"));
  }

  [Test]
  public void APlainFieldACallReadsWhileItIsNamed_IsTheField() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("shapes.mjs", Shapes).Module!));
    Assert.That(text, Does.Not.Contain("let t1: &mut [i32] = &mut self.prev;"));
    Assert.That(text, Does.Contain("self.prev["));
  }

  /// <summary>The object given another while the field's variable lives: the variable would name the other object's field.</summary>
  [Test]
  public void AnObjectGivenAnotherWhileItsFieldIsNamed_IsRefused() {
    const string source = """
      class F { constructor() { /** @type {int32[]} */ this.c = new Int32Array(4); } }
      /** @param {F} a @param {F} b @returns {int32} */
      export function g(a, b) { let f = a; const s = f.c; f = b; s[0] = f.c[1] + 1; return s[0] + f.c[0]; }
      """;
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("given.mjs", source).Module!).Select(problem => problem.Message), Has.Some.Contain("touches the field otherwise"));
  }

  /// <summary>A typed array of an object a field holds, <c>this.perm.words</c>, written through the variable the store binds while a method of that object runs (aead/gimli24.js).</summary>
  private const string Held = """
    class Perm {
      constructor() { this.words = new Uint32Array(4); }
      permute() { for (let i = 0; i < 4; i++) this.words[i] = (this.words[i] * 3 + i) >>> 0; }
    }
    class Inst {
      constructor() { this.perm = new Perm(); }
      /** @param {int32} n */
      absorb(n) {
        const w = n & 3;
        this.perm.words[w] = (this.perm.words[w] ^ 0x01) >>> 0;
        this.perm.words[3] = (this.perm.words[3] ^ 0x0100) >>> 0;
        this.perm.permute();
      }
      REPLACE
    }
    /** @returns {number} */
    export function run() { const a = new Inst(); a.absorb(1); a.absorb(6); return a.perm.words[1] + a.perm.words[3]; }
    """;

  /// <summary>The field of a field read as the field where each use stands: nothing replaces the object or its array while the variable lives (#2900).</summary>
  [Test]
  public void AFieldOfAFieldTouchedOtherwise_IsTheField() {
    var module = JavaScriptFrontend.Import("held.mjs", Held.Replace("REPLACE", "", System.StringComparison.Ordinal)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain(".words.borrow_mut()["));
  }

  /// <summary>The object replaced after the variable's last use: what the variable named is no longer read.</summary>
  [Test]
  public void AFieldOfAFieldWhoseObjectIsReplacedAfterItsLastUse_IsTheField() {
    var source = Held.Replace("this.perm.permute();", "this.renew();", System.StringComparison.Ordinal).Replace("REPLACE", "renew() { this.perm = new Perm(); }", System.StringComparison.Ordinal);
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("after.mjs", source).Module!), Is.Empty);
  }

  /// <summary>
  /// The same where a call inside the store replaces the object the field holds: JavaScript stores into the array it read
  /// before the call, which a read of the field at the store would miss.
  /// </summary>
  [Test]
  public void AFieldOfAFieldWhoseObjectACallReplacesWhileItIsNamed_IsRefused() {
    var source = Held.Replace("(this.perm.words[w] ^ 0x01) >>> 0", "(this.perm.words[w] ^ this.renew()) >>> 0", System.StringComparison.Ordinal)
      .Replace("REPLACE", "/** @returns {int32} */\n      renew() { this.perm = new Perm(); return 1; }", System.StringComparison.Ordinal);
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("renewed.mjs", source).Module!).Select(problem => problem.Message), Has.Some.Contain("touches the field otherwise"));
  }

  /// <summary>
  /// The arrays of an object a field holds, <c>const k1 = this._keyParts.k1;</c> of modes/ede.js (#3286): <c>CALL</c> may replace the
  /// object, a setter of another box that stores <c>parts</c>, and <c>WRITE</c> may write the variable.
  /// </summary>
  private const string Keyed = """
    class Parts {
      /** @param {uint8[]} a @param {uint8[]} b */
      constructor(a, b) { /** @type {uint8[]} */ this.a = a; /** @type {uint8[]} */ this.b = b; }
    }
    class Box {
      constructor() { /** @type {Parts} */ this.parts = new Parts([1, 2], [3, 4]); /** @type {Box} */ this.inner = null; }
      /** @param {uint8[]} key */
      set key(key) { this.parts = new Parts(key.slice(0, 2), key.slice(2, 4)); }
      /** @returns {int32} */
      sum() {
        /** @type {uint8[]} */
        const a = this.parts.a;
        /** @type {uint8[]} */
        const b = this.parts.b;
        CALL
        WRITE
        return a[0] + b[1];
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const x = new Box(); x.inner = new Box(); x.key = [k, 2, 3, 4]; return x.sum(); }
    """;

  private static Polypiler.Core.IR.IrModule KeyedModule(string call, string write)
    => JavaScriptFrontend.Import("keyed.mjs", Keyed.Replace("CALL", call, System.StringComparison.Ordinal).Replace("WRITE", write, System.StringComparison.Ordinal)).Module!;

  /// <summary>Nothing replaces the object or its arrays while the variables live: they are read as the fields where each use stands.</summary>
  [Test]
  public void TheArraysOfAHeldObjectNothingReplaces_AreTheFields() {
    var module = KeyedModule("", "");
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Not.Contain("let a: "));
  }

  /// <summary>A call that may replace the object, and nothing writes the arrays: the variables are copies, which stay alike.</summary>
  [Test]
  public void TheArraysOfAHeldObjectACallMayReplace_NobodyWrites_AreCopies() {
    var module = KeyedModule("if (this.inner !== null) this.inner.key = a;", "");
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Match(@"let a: Vec<\w+> = self\s+\.parts\s+\.borrow\(\)[^;]*\.a\s+\.borrow\(\)\s+\.to_vec\(\);"));
  }

  /// <summary>The same where the function writes the variable: the copy would part from the field's array.</summary>
  [Test]
  public void TheArraysOfAHeldObjectACallMayReplace_TheVariableWritten_IsRefused()
    => Assert.That(RustCrates.Check(KeyedModule("if (this.inner !== null) this.inner.key = a;", "a[0] = 9;")).Select(problem => problem.Message),
      Has.Some.Contain("touches the field otherwise"));

  /// <summary>The same where another function writes the field's array: the copy would miss the write.</summary>
  [Test]
  public void TheArraysOfAHeldObjectACallMayReplace_TheFieldWritten_IsRefused() {
    var source = Keyed.Replace("CALL", "if (this.inner !== null) this.inner.key = a;", System.StringComparison.Ordinal).Replace("WRITE", "", System.StringComparison.Ordinal)
      .Replace("/** @returns {int32} */", "poke() { this.parts.a[1] = 7; }\n      /** @returns {int32} */", System.StringComparison.Ordinal);
    Assert.That(source, Does.Contain("poke()"));
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("poked.mjs", source).Module!).Select(problem => problem.Message), Has.Some.Contain("touches the field otherwise"));
  }

  /// <summary>
  /// <see cref="Keyed"/> with <c>CALL</c> the call that may replace the object, then <c>WRITE</c>, and with members of the class
  /// that keep an array they are given, write it and give it back.
  /// </summary>
  private static string[] KeptProblems(string write, string members) {
    if (write.Contains("this.pass", System.StringComparison.Ordinal))
      members += Pass;
    // A Windows checkout carries CRLF in raw strings: the anchor and the members are matched with LF.
    members = members.ReplaceLineEndings("\n");
    var source = Other + Keyed.ReplaceLineEndings("\n").Replace("CALL", "if (this.inner !== null) this.inner.key = a;", System.StringComparison.Ordinal).Replace("WRITE", write, System.StringComparison.Ordinal)
      .Replace("/** @returns {int32} */\n  sum", members + "\n  /** @returns {int32} */\n  sum", System.StringComparison.Ordinal);
    Assert.That(source, Does.Contain(members));
    var imported = JavaScriptFrontend.Import("kept.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return [.. RustCrates.Check(imported.Module!).Select(problem => problem.Message)];
  }

  private const string Other = """
    class Other {
      /** @param {uint8[]} c */
      constructor(c) { /** @type {uint8[]} */ this.c = c; }
    }

    """;

  /// <summary>What <see cref="Keeper"/> adds where the array is written through the field that keeps it.</summary>
  private const string Hit = "\n  hit() { this.kept[0] = 33; }";

  /// <summary>A method that hands the array on to <c>keep</c>, only where a case calls it: JSDoc types the parameter of a method nobody calls by its body.</summary>
  private const string Pass = "\n  /** @param {uint8[]} z */ pass(z) { this.keep(z); }";

  /// <summary>Members that keep an array they are given.</summary>
  private const string Keeper = """
    /** @type {uint8[]} */ kept = [0];
      /** @param {uint8[]} z */ keep(z) { this.kept = z; }
    """;

  /// <summary>
  /// The variable goes to a place that writes the array, which .NET shares with the field and a copy would part from it: kept by a
  /// field written, through a method, a method that calls one, a constructor or the function's own store, or given back.
  /// </summary>
  [TestCase("this.kept = a; this.hit();", TestName = "ACopiedArray_StoredInAFieldThatIsWritten_IsRefused")]
  [TestCase("this.keep(a); this.hit();", TestName = "ACopiedArray_KeptByAMethodInAFieldThatIsWritten_IsRefused")]
  [TestCase("this.pass(a); this.hit();", TestName = "ACopiedArray_KeptThroughTwoMethodsInAFieldThatIsWritten_IsRefused")]
  [TestCase("const q = new Other(a); q.c[0] = 12;", TestName = "ACopiedArray_KeptByAConstructorInAFieldThatIsWritten_IsRefused")]
  public void TheArrayOfAHeldObjectACallMayReplace_GivenToAPlaceThatIsWritten_IsRefused(string write)
    => Assert.That(KeptProblems(write, Keeper + Hit), Has.Some.Contain("touches the field otherwise").Or.Some.Contain("given away as a whole"));

  /// <summary>The same places where nobody writes the array: the copies stay alike.</summary>
  [TestCase("this.kept = a;", TestName = "ACopiedArray_StoredInAFieldNobodyWrites_IsCopied")]
  [TestCase("this.pass(a);", TestName = "ACopiedArray_KeptThroughTwoMethodsInAFieldNobodyWrites_IsCopied")]
  [TestCase("const q = new Other(a);", TestName = "ACopiedArray_KeptByAConstructorInAFieldNobodyWrites_IsCopied")]
  [TestCase("const q = a.slice(0, 1); q[0] = 9;", TestName = "ACopiedArray_SlicedAndTheSliceWritten_IsCopied")]
  [TestCase("for (const x of a) this.n += x;", TestName = "ACopiedArray_Walked_IsCopied")]
  public void TheArrayOfAHeldObjectACallMayReplace_GivenToAPlaceNobodyWrites_IsNotRefused(string write)
    => Assert.That(KeptProblems(write, Keeper + "\n  /** @type {int32} */ n = 0;"), Is.Empty);

  /// <summary>A function that gives the variable back shares the field's array with its caller, which may write it.</summary>
  [Test]
  public void TheArrayOfAHeldObjectACallMayReplace_GivenBack_IsRefused()
    => Assert.That(KeptProblems("", """
      /** @returns {uint8[]} */
        get() { /** @type {uint8[]} */ const g = this.parts.a; this.inner.key = [9, 8, 7, 6]; return g; }
        /** @returns {int32} */
        poke() { const g = this.get(); g[0] = 44; return this.parts.a[0]; }
      """), Has.Some.Contain("touches the field otherwise").Or.Some.Contain("given away as a whole"));

  /// <summary>An array that may be null is copied where it is one and stays null where it is not.</summary>
  [Test]
  public void TheArrayOfAHeldObjectThatMayBeNull_IsCopiedWhereItIsOne() {
    var source = Keyed.Replace("new Parts(key.slice(0, 2)", "new Parts(key.length > 9 ? key.slice(0, 2) : null", System.StringComparison.Ordinal)
      .Replace("CALL", "this.inner.key = [9, 8, 7, 6];", System.StringComparison.Ordinal).Replace("WRITE", "if (a === null) return 5;", System.StringComparison.Ordinal);
    var module = JavaScriptFrontend.Import("maybe.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Match(@"let a: Option<Vec<\w+>> =\s+(if [^{]*is_none\(\)|match )"));
  }

}
