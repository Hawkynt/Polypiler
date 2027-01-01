using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    private const string VolatileGet = "ply_volatile_get";

    private const string VolatileSet = "ply_volatile_set";

    /// <summary>
    /// A load through a volatile view (#2048): <c>ply_volatile_get(s, i)</c>, whose one unsafe block is
    /// <c>core::ptr::read_volatile</c> of the element the index names, after the bounds check a plain access has.
    /// </summary>
    private RsExpression VolatileLoad(IrArrayLoad load) {
      if (!this.AllowsVolatile())
        return new RsPath("_refused");

      this.Ledger(VolatileGet);
      this.Spell(VolatileGet, () => this.SpelledFallible(() => {
        var place = new RsReference(false, this.Element(new RsPath("s"), new RsPath("i"), load.Type));
        var read = new RsUnsafe(new RsBlock([], new RsCall(new RsPath("core::ptr::read_volatile"), [place])));
        var body = new RsBlock([new RsComment("SAFETY: `&s[i]` is a live, aligned, initialized element of `s`, checked against its length.")], read);
        return new RsFunction(VolatileGet, "", [new RsParameter("s", "&[T]"), new RsParameter("i", "usize")], "T", body) { Generics = "<T: Copy>", Attributes = ["allow(unsafe_code)"] };
      }));
      return this.Spelled(new RsCall(new RsPath(VolatileGet), [this.ArrayTarget(load.Array), this.Index(load.Index)]) { Type = load.Type });
    }

    /// <summary>
    /// A store through a volatile view (#2048): <c>ply_volatile_set(s, i, v)</c>, <c>core::ptr::write_volatile</c>
    /// of the element after the bounds check. The index is bound first when it is no variable or constant, as
    /// the IR evaluates it before the value.
    /// </summary>
    private void VolatileStore(IrStore store, List<RsStatement> into) {
      if (!this.AllowsVolatile())
        return;

      this.Ledger(VolatileSet);
      this.Spell(VolatileSet, () => this.SpelledFallible(() => {
        var place = new RsReference(true, this.Element(new RsPath("s"), new RsPath("i"), store.Value.Type, true));
        var write = new RsUnsafe(new RsBlock([], new RsCall(new RsPath("core::ptr::write_volatile"), [place, new RsPath("v")])));
        var body = new RsBlock([
          new RsComment("SAFETY: `&mut s[i]` is a live, aligned element of `s`, checked against its length, borrowed exclusively."),
          new RsExpressionStatement(write)
        ], null);
        return new RsFunction(VolatileSet, "", [new RsParameter("s", "&mut [T]"), new RsParameter("i", "usize"), new RsParameter("v", "T")], null, body) { Generics = "<T>", Attributes = ["allow(unsafe_code)"] };
      }));
      var index = this.Index(store.Index);
      if (store.Index is not (IrLocalRef or IrConst)) {
        var name = this.Temporary("index");
        into.Add(new RsLet(name, false, null, index));
        index = new RsPath(name);
      }

      // The value before the call, which borrows the view exclusively: a value that reads the view again,
      // p[0] = p[0] + 1, would borrow it a second time.
      var value = this.ElementValue(store.Value);
      if (store.Value is not (IrLocalRef or IrConst or IrConstRef)) {
        var name = this.Temporary("value");
        into.Add(new RsLet(name, false, null, value));
        value = new RsPath(name);
      }

      into.Add(new RsExpressionStatement(this.Spelled(new RsCall(new RsPath(VolatileSet), [this.ArrayTarget(store.Array, true), index, value]))));
    }

    /// <summary>
    /// Whether the profile allows the unsafe block a volatile access needs (#460): without <c>allowUnsafe</c> the
    /// crate forbids unsafe code, and the access is refused with <c>PLY1567</c>, once per function.
    /// </summary>
    private bool AllowsVolatile() {
      if (this._profile.AllowUnsafe)
        return true;

      var what = $"volatile access in '{this._function.Name}'";
      if (this._refused.Add(what))
        this._problems.Add(OverlayNeedsUnsafeDescriptor.At($"{what} requires unsafe Rust; the target profile sets allowUnsafe to false"));
      return false;
    }

    /// <summary>Records the use of a volatile spelling function in the unsafe ledger, once per function.</summary>
    private void Ledger(string helper) {
      if (!this._unsafe.Any(use => use.Helper == helper && use.Function == this._function.Name))
        this._unsafe.Add(new RustUnsafeUse(helper, this._function.Name, "volatile access"));
    }

  }

}
