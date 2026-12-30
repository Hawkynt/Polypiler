using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Which statements may write a field <c>_p</c> (#2995), read from the source alone: also for constructs the import refuses today, so
/// that supporting one later never makes a read behind a test wrong.
/// </summary>
[TestFixture]
public sealed class JavaScriptFieldWritesTests {

  private const string Source = """
    let held = null;
    function wipe(o) { o._p = null; }
    function clean(o) { return o._p; }
    function even(o, n) { return n > 0 ? odd(o, n - 1) : o._p; }
    function odd(o, n) { if (n > 5) wipe(o); return even(o, n - 1); }
    function run(clean, o) { return clean(o); }
    const table = { erase(o) { o._p = null; }, look(o) { return o._p; } };
    class Writer { constructor(o) { o._p = null; } }
    class Heir extends Writer { }
    class Far extends Heir { constructor() { super(held); this.x = 1; } }
    class Own { constructor() { this._p = 1; this.v = 0; } }
    class Starts { x = wipe(held); }
    class Plain { x = 1; look() { return this.x; } }
    class Fails extends Missing { constructor() { super(); } }
    class D extends Own {
      constructor() { super(); this._p = null; }
      clear() { this._p = null; }
      peek() { return this._p; }
      get dirty() { this._p = null; return 1; }
      get tidy() { return 1; }
      set z(v) { this._p = v; }
      set q(v) { this.w = v; }
      * walk() { yield 1; this._p = null; }
      async run(T, i, o, k) {
        STATEMENT
      }
    }
    """;

  private static bool MayWrite(string statement, string key) {
    var source = Source.Replace("STATEMENT", statement, System.StringComparison.Ordinal);
    var comments = new List<Comment>();
    var program = new Parser(new ParserOptions { EcmaVersion = EcmaVersion.ES2022, OnComment = (in Comment comment) => comments.Add(comment) }).ParseScript(source);
    var collector = new FunctionCollector(source, comments);
    var candidates = collector.Collect(program);
    var run = candidates.Single(candidate => candidate.Key == "run");
    var body = (BlockStatement)run.Function.Body;
    return new FieldWrites(program, candidates, collector.Classes).MayWrite(body.Body[0], key, run.Class);
  }

  /// <summary>Every way a statement may write the field: itself, through a target of any form, or through what it runs.</summary>
  [TestCase("this._p = 1;")]
  [TestCase("o._p += 1;")]
  [TestCase("this._p++;")]
  [TestCase("delete o._p;")]
  [TestCase("o['_p'] = 1;")]
  [TestCase("this[k] = 1;")]
  [TestCase("delete this[k];")]
  [TestCase("[this._p] = [1];")]
  [TestCase("({ a: o._p } = { a: 1 });")]
  [TestCase("for (this._p of T) { }")]
  [TestCase("for (o._p in T) { }")]
  [TestCase("for (const key in T) o[key] = T[key];")]
  [TestCase("for (const key of Object.keys(T)) o[key] = T[key];")]
  [TestCase("Object.assign(o, T);")]
  [TestCase("Reflect.set(o, k, 1);")]
  [TestCase("wipe(this);")]
  [TestCase("even(this, 9);")]
  [TestCase("odd(this, 9);")]
  [TestCase("wipe.call(null, this);")]
  [TestCase("T.forEach(wipe);")]
  [TestCase("T.forEach(x => { x._p = 1; });")]
  [TestCase("table.erase(this);")]
  [TestCase("table[k](this);")]
  [TestCase("this.clear();")]
  [TestCase("this.clear.call(this);")]
  [TestCase("T[i] = this.dirty;")]
  [TestCase("this.z = 1;")]
  [TestCase("this.z++;")]
  [TestCase("for (const x of this.walk()) { }")]
  [TestCase("for await (const x of T) { }")]
  [TestCase("await T;")]
  [TestCase("new Writer(this);")]
  [TestCase("new Heir(this);")]
  [TestCase("new Far();")]
  [TestCase("new Starts();")]
  [TestCase("new Fails();")]
  [TestCase("new Unknown();")]
  [TestCase("new (T[0])();")]
  [TestCase("new T(this);")]
  public void AStatementThatMayWriteTheField_IsFound(string statement) => Assert.That(MayWrite(statement, "_p"), Is.True);

  /// <summary>
  /// What writes no such field: stores of other keys and of elements, calls of functions, members and constructors that only read it, and
  /// the library's.
  /// </summary>
  [TestCase("this._q = this._p;")]
  [TestCase("T[i] = this._p;")]
  [TestCase("T[0]++;")]
  [TestCase("i = 1;")]
  [TestCase("[T, i] = [i, T];")]
  [TestCase("clean(this);")]
  [TestCase("Math.max(1, Number(i));")]
  [TestCase("Object.keys(o);")]
  [TestCase("table.look(this);")]
  [TestCase("this.peek();")]
  [TestCase("T[i] = this.tidy;")]
  [TestCase("this.q = 1;")]
  [TestCase("new Own();")]
  [TestCase("new Plain();")]
  [TestCase("new Uint8Array(4);")]
  [TestCase("for (const x in T) { i += x; }")]
  public void AStatementThatOnlyReads_IsNone(string statement) => Assert.That(MayWrite(statement, "_p"), Is.False);

  /// <summary>A call of a function value may reach the functions the file takes as values, and only those.</summary>
  [TestCase("const f = wipe; T[0](this);", true)]
  [TestCase("i(this);", false)]
  [TestCase("T[i](this);", true)]
  [TestCase("clean(this); T.map(T.f);", false)]
  public void ACallOfAValue_ReachesWhatTheFileTakesAsValues(string statement, bool expected)
    => Assert.That(MayWrite("{ " + statement + " }", "_p"), Is.EqualTo(expected));

}
