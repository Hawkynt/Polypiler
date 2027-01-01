using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The number of elements of every global array, which never changes.</summary>
    private readonly Dictionary<string, int> _globalLengths = new(System.StringComparer.Ordinal);

    /// <summary>Whether a global has no atomic type and is held in a <c>Mutex</c>.</summary>
    private static bool IsLocked(IrGlobal global) => Atomic(global.Type) is null && !IsThreadLocalType(global.Type);

    /// <summary>The effects of the module's functions, found when a first value made later needs them.</summary>
    private IrEffectTable? _effects;

    /// <summary>
    /// Whether a table a function makes gives on first use what it gives at the module's start (#2622). The IR keeps an
    /// initializer's functions off the globals; the call is handed constants and tables nothing writes, reads nothing but
    /// those, and writes only the elements of arrays its functions make or are handed new. A trap or a loop without end is
    /// the one difference: where the start of the module would throw or hang, the first use panics or hangs.
    /// </summary>
    private bool MadeAlike(IrCall made) {
      var tables = new HashSet<string>(StringComparer.Ordinal);
      foreach (var argument in made.Arguments) {
        if (argument is IrGlobalRef { Global: var table } && this.IsUnwrittenTable(table))
          tables.Add(table.Name);
        else if (argument is not IrConst)
          return false;
      }

      var effects = (this._effects ??= IrEffectQuery.Of(this._module)).Expression(made);
      if (effects.ReadsEverything || effects.WritesEverything || effects.Writes.Any(place => place.Kind != IrPlaceKind.Elements)
        || effects.Reads.Any(place => place.Kind != IrPlaceKind.Elements && !(place.Kind == IrPlaceKind.Global && tables.Contains(place.Name))))
        return false;

      // The elements written are those of arrays the functions make themselves, in variables never given another, or
      // handed to a parameter by every call the first value makes of the function (the low part of a double-double).
      var byName = this._module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var reached = new HashSet<string>(StringComparer.Ordinal);
      var pending = new Stack<string>([made.Function]);
      // What the calls hand a parameter that is no new array: a parameter of the caller, as new as what that is handed, or anything else.
      var handed = new Dictionary<(string Function, int Index), List<(string Function, int Index)?>>();
      var written = new List<(string Function, int Index)>();
      while (pending.TryPop(out var name)) {
        if (!reached.Add(name))
          continue;

        var function = byName[name];
        var statements = IrClosures.Within(function.Body).ToList();
        bool Kept(IrLocal local) => !statements.Any(statement => statement is IrAssign assign && assign.Local == local);
        int Parameter(IrExpr array) => array is IrLocalRef { Local: var local } && Kept(local) ? function.Parameters.ToList().IndexOf(local) : -1;
        bool Fresh(IrExpr array) => array is IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }
          || array is IrLocalRef { Local: var local } && Kept(local) && !function.Parameters.Contains(local)
          && statements.Any(statement => statement is IrDeclare { Initializer: IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } } declare && declare.Local == local);
        bool Writable(IrExpr array) {
          if (Fresh(array))
            return true;
          if (Parameter(array) is not (>= 0 and var index))
            return false;
          written.Add((name, index));
          return true;
        }

        if (!statements.All(statement => statement is not IrStore store || Writable(store.Array))
          || IrTree.Nodes(function.Body).Any(node => node is IrStep { Target: IrArrayLoad stepped } && !Writable(stepped.Array)))
          return false;
        foreach (var call in IrTree.Nodes(function.Body).OfType<IrCall>()) {
          pending.Push(call.Function);
          for (var index = 0; index < call.Arguments.Count; ++index) {
            var argument = call.Arguments[index];
            if (!argument.Type.IsArray || Fresh(argument))
              continue;
            if (!handed.TryGetValue((call.Function, index), out var sources))
              handed[(call.Function, index)] = sources = [];
            sources.Add(Parameter(argument) is >= 0 and var at ? (name, at) : null);
          }
        }
      }

      // The parameters of the first call are handed what the initializer gives, tables its writes would change; a parameter
      // handed one of those, or anything else that is no new array, drops out, until none does.
      var stale = new HashSet<(string Function, int Index)>(handed.Where(entry => entry.Value.Any(source => source is null)).Select(entry => entry.Key)
        .Concat(made.Arguments.Select((_, index) => (made.Function, index))));
      for (var changed = true; changed;) {
        changed = false;
        foreach (var (parameter, sources) in handed)
          if (!stale.Contains(parameter) && sources.Any(source => source is { } from && stale.Contains(from)))
            changed |= stale.Add(parameter);
      }

      return written.All(parameter => !stale.Contains(parameter));
    }

    /// <summary>
    /// Whether a first value writes nothing and reads only other globals of the module that no statement assigns and
    /// whose first values read and write nothing: made on first use, it gives what it gives at the module's start.
    /// </summary>
    private bool ReadsOnlyFixed(IrGlobal global, IrExpr first) {
      var effects = this._effects!;
      if (effects.Expression(first) is not { WritesAnything: false, ReadsEverything: false, Reads: var reads } || reads.Any(place => place.Kind != IrPlaceKind.Global))
        return false;

      var assigned = this._module.Functions.SelectMany(function => IrClosures.Within(function.Body)).OfType<IrGlobalAssign>().Select(assign => assign.Global.Name).ToHashSet();
      var read = IrTree.Nodes(first).OfType<IrGlobalRef>().Select(reference => reference.Global).ToList();
      return read.Count > 0 && read.All(other => other != global && !assigned.Contains(other.Name)
        && (this.FirstValue(other) is not { } value || effects.Expression(value) is { WritesAnything: false, ReadsAnything: false }));
    }

    /// <summary>
    /// A global that has no atomic form, as a static of the process behind a <c>Mutex</c> (Rust 1.63 made
    /// <c>Mutex::new</c> const): an array as the fixed array it always is, <c>Mutex&lt;[u32; 4]&gt;</c>, one a statement replaces as
    /// <c>Mutex&lt;Vec&lt;u32&gt;&gt;</c> (#3938), a
    /// string as <c>Mutex&lt;Vec&lt;u16&gt;&gt;</c>, a floating-point number and an enum as themselves. A first value
    /// Rust cannot make in a constant - a string that is not empty - is made on first use by a
    /// <c>LazyLock</c> (Rust 1.80). A <c>thread_local!</c> would give each thread a global of its own,
    /// where .NET has one for the process.
    /// </summary>
    private RsConst? LockedGlobal(IrGlobal global) {
      string type;
      RsExpression initial;
      var lazy = false;
      var first = this.FirstValue(global);
      if (global.Type.IsArray && global.Type.Element is { } replacedElement && (IsValue(replacedElement) || replacedElement.IsString)
          && this.IsReplaced(global)) {
        // An array a statement replaces with another of any length (#3938) is the Vec a reassignable array local is, made on first use
        // where it starts with elements, as vec! is no constant.
        type = $"Vec<{this.Type(replacedElement)}>";
        initial = first is null or IrNewArray { Length: IrConst { Value: 0 } } ? new RsCall(new RsPath("Vec::new"), []) : this.Expression(first);
        lazy = initial is not RsCall { Callee: RsPath { Name: "Vec::new" } };
      } else if (global.Type.IsArray && global.Type.Element is { } element && (IsValue(element) || element.IsString)) {
        var elementType = this.Type(element);
        List<RsExpression> values;
        switch (first) {
          case IrNewArray { Length: IrConst { Value: >= 0 } length } when !element.IsString:
            this._globalLengths[global.Name] = (int)length.Value;
            type = $"[{elementType}; {length.Value.ToString(CultureInfo.InvariantCulture)}]";
            initial = new RsArray([this.Zero(element)]) { Count = new RsLiteral(length.Value.ToString(CultureInfo.InvariantCulture)) };
            break;
          case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } listed when listed.Arguments.All(argument => argument is IrConst || argument is IrStrConst):
            values = [.. listed.Arguments.Select(argument => argument is IrStrConst { Value.Length: 0 } ? new RsCall(new RsPath("Vec::new"), []) : argument is IrStrConst ? this.StringValue(argument) : Literal((IrConst)argument))];
            lazy = listed.Arguments.Any(argument => argument is IrStrConst { Value.Length: > 0 });
            this._globalLengths[global.Name] = values.Count;
            type = $"[{elementType}; {values.Count.ToString(CultureInfo.InvariantCulture)}]";
            initial = new RsArray(values);
            break;
          case IrCall made when !element.IsString && this.MadeAlike(made):
            // A table a function makes, `const SQUASH = buildSquashTable();`: made on first use, which gives what the
            // module's start gives where the call reads and writes nothing that changes (#2622).
            type = $"Vec<{elementType}>";
            initial = this.Vector(made);
            lazy = true;
            break;
          default:
            this.Refuse($"a global array of the type {global.Type} without a first value of a known length");
            return null;
        }
      } else if (global.Type.IsString) {
        type = OwnedString;
        lazy = global.Initializer is IrStrConst { Value.Length: > 0 };
        initial = global.Initializer is null or IrStrConst { Value.Length: 0 } ? new RsCall(new RsPath("Vec::new"), []) : this.StringValue(global.Initializer);
      } else if (global.Type.IsFloat) {
        type = TypeName(global.Type)!;
        initial = first switch {
          null => Literal(new IrConst(global.Type, 0)),
          IrConst constant => Literal(constant),
          _ => this.Refuse("a global with a computed first value")
        };
      } else if (global.Type.IsEnum) {
        type = this.Type(global.Type);
        initial = first switch {
          null => this.EnumConstant(new IrConst(global.Type, 0)),
          IrConst constant => this.EnumConstant(constant),
          _ => this.Refuse("a global with a computed first value")
        };
      } else if (global.Type.IsBigInt) {
        // No function of the struct is const: the first value is made on first use (#2502).
        type = this.BigType();
        lazy = true;
        initial = first switch {
          null => this.BigLiteral(0),
          // Made later than the source makes it: only a value that reads and writes nothing is the same then.
          _ when (this._effects ??= IrEffectQuery.Of(this._module)).Expression(first) is { WritesAnything: false, ReadsAnything: false } => this.Expression(first),
          // Or one that reads only globals nothing assigns, whose own first values read nothing, P_MINUS_2 = P - 2n (#2625):
          // those hold the value the module's start gave them whenever this one is made, and no two wait on each other.
          _ when this.ReadsOnlyFixed(global, first) => this.Expression(first),
          _ => this.Refuse("a global with a computed first value")
        };
      } else if (global.Type.IsArray && global.Type.Element is { IsBigInt: true }) {
        // A table of BigInts the module computes once and only reads by element, block/hpc.js's Perma (#3162): made on first
        // use, which gives what the module's start gives where its elements read and write nothing that changes.
        if (first is not IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } listed || !this.ReadByElementOnly(global)
            || listed.Arguments.Any(argument => (this._effects ??= IrEffectQuery.Of(this._module)).Expression(argument) is not { WritesAnything: false, ReadsAnything: false }
              && !this.ReadsOnlyFixed(global, argument))) {
          this.Refuse($"a global of the type {global.Type}");
          return null;
        }

        type = $"Vec<{this.BigType()}>";
        lazy = true;
        initial = new RsMacro("vec", [new RsArray([.. listed.Arguments.Select(this.Expression)])]) { Bracketed = true };
      } else {
        this.Refuse($"a global of the type {global.Type}");
        return null;
      }

      if (!this.Has(RustCapabilities.ConstMutex)) {
        this.Refuse($"a global of the type {global.Type} (a Mutex in a static, Rust 1.63)");
        return null;
      }

      if (lazy && !this.Has(RustCapabilities.LazyLock)) {
        this.Refuse($"a global of the type {global.Type} with a first value made at run time (LazyLock, Rust 1.80)");
        return null;
      }

      this._uses.Add("std::sync::Mutex");
      this._uses.Add("std::sync::PoisonError");
      this.StringHelper("ply_with");
      RsExpression locked = new RsCall(new RsPath("Mutex::new"), [initial]);
      if (!lazy)
        return new RsConst(this._globals[global.Name], "", $"Mutex<{type}>", locked) { IsStatic = true };

      this._uses.Add("std::sync::LazyLock");
      return new RsConst(this._globals[global.Name], "", $"LazyLock<Mutex<{type}>>", new RsCall(new RsPath("LazyLock::new"), [new RsClosure(false, [], locked)])) { IsStatic = true };
    }

    /// <summary>
    /// An access of a locked global: <c>ply_with(&amp;NAME, |name| access)</c>, which holds the lock for
    /// the access alone - every operand that may take a lock itself is evaluated before.
    /// </summary>
    private RsExpression WithLocked(IrGlobal global, System.Func<RsExpression, RsExpression> access) {
      var own = global.Name[(global.Name.LastIndexOf('.') + 1)..].TrimStart('_');
      // A keyword is no name of a closure's parameter, raw or not: it takes a trailing underscore (gen_ of GEN).
      var snake = own.Length == 0 ? "value" : RustNames.Snake(own, this.Edition);
      var name = this.Fresh(snake.StartsWith("r#", System.StringComparison.Ordinal) ? snake[2..] + "_" : snake);
      var value = new RsPath(name) { Type = global.Type };
      return new RsCall(new RsPath(this.StringHelper("ply_with")), [new RsReference(false, new RsPath(this._globals[global.Name])), new RsClosure(false, [new RsParameter(name, "")], access(value))]);
    }

    /// <summary>A name for a closure's parameter that no variable of the function has.</summary>
    private string Fresh(string stem) {
      var name = stem;
      for (var suffix = 1; this._taken.Contains(name); ++suffix)
        name = stem + suffix.ToString(CultureInfo.InvariantCulture);

      return name;
    }

    /// <summary>Whether evaluating an expression may take a lock or have an effect: a call, a step, a bind, a locked global.</summary>
    private static bool MayLock(IrExpr expression)
      => IrTree.Nodes(expression).Any(node => node is IrCall or IrInvoke or IrMethodCall or IrStep or IrBind || node is IrGlobalRef { Global: var global } && (IsLocked(global) || IsThreadLocalType(global.Type)));

    /// <summary>A value, bound first into a statement where it may take a lock: the binding's name, or the value as it is.</summary>
    private RsExpression Settled(IrExpr value, string stem, List<RsStatement> before, System.Func<IrExpr, RsExpression> write) {
      if (!MayLock(value))
        return write(value);

      var name = this.Temporary(stem);
      before.Add(new RsLet(name, false, null, write(value)));
      return new RsPath(name) { Type = value.Type };
    }

    /// <summary>The value of a locked global that is no array: a copy, <c>ply_with(&amp;TEXT, |text| text.clone())</c> of a string or a <c>bigint</c>.</summary>
    private RsExpression LockedValue(IrGlobal global)
      => this.WithLocked(global, value => global.Type.IsString || global.Type.IsBigInt ? new RsMethodCall(value, "clone", []) { Type = global.Type } : new RsUnary("*", value) { Type = global.Type });

    /// <summary>An element of a locked global array: <c>ply_with(&amp;TABLE, |table| table[i])</c>, a string cloned.</summary>
    private RsExpression LockedElement(IrGlobal global, IrExpr index) {
      this.CheckReplaced(global, index);
      var before = new List<RsStatement>();
      var at = this.Settled(index, "index", before, this.Index);
      var read = this.Results
        ? this.Checked(this.WithLocked(global, value => new RsMethodCall(new RsMethodCall(value, "get", [at]), global.Type.Element! is { IsString: true } or { IsBigInt: true } ? "cloned" : "copied", [])), IrTrap.IndexOutOfRange)
        : this.WithLocked(global, value => {
          RsExpression element = new RsIndex(value, at) { Type = global.Type.Element };
          return global.Type.Element! is { IsString: true } or { IsBigInt: true } ? new RsMethodCall(element, "clone", []) { Type = global.Type.Element } : element;
        });
      return before.Count == 0 ? read : new RsBlockExpression(new RsBlock(before, read)) { Type = global.Type.Element };
    }

    /// <summary>Whether every function reads a global array only by its elements and its length: no store, no step, no use of it whole.</summary>
    private bool ReadByElementOnly(IrGlobal global) {
      bool Names(IrExpr expression) => expression is IrGlobalRef { Global: var other } && other == global;
      foreach (var function in this._module.Functions)
        foreach (var statement in IrClosures.Within(function.Body)) {
          if (statement is IrStore store && Names(store.Array) || statement is IrGlobalAssign assign && assign.Global == global)
            return false;
          foreach (var expression in IrTree.Expressions(statement))
            if (!ElementsOnly(expression))
              return false;
        }

      return true;

      bool ElementsOnly(IrExpr expression) => expression switch {
        IrArrayLoad { Array: var array } load when Names(array) => ElementsOnly(load.Index),
        IrArrayLength { Array: var array } when Names(array) => true,
        IrStep { Target: IrArrayLoad { Array: var array } } when Names(array) => false,
        _ when Names(expression) => false,
        _ => IrTree.Operands(expression).All(ElementsOnly)
      };
    }

    /// <summary>A global written as a whole: its value first, then <c>ply_with(&amp;TEXT, |text| *text = value)</c>.</summary>
    private void LockedAssign(IrGlobalAssign assign, List<RsStatement> into) {
      var value = this.Settled(assign.Value, "value", into, write => assign.Global.Type.IsString ? this.StringValue(write)
        : assign.Global.Type.IsArray ? this.Replacement(assign.Global, write) : this.Expression(write));
      into.Add(new RsExpressionStatement(this.WithLocked(assign.Global, place => new RsAssign(new RsUnary("*", place), "=", value))));
    }

    /// <summary>An element of a global array written: the index, then the value, then <c>ply_with(&amp;TABLE, |table| table[i] = v)</c>.</summary>
    private void LockedStore(IrStore store, IrGlobal global, List<RsStatement> into) {
      this.CheckReplaced(global, store.Index, store.Value);
      var at = this.Settled(store.Index, "index", into, this.Index);
      var value = this.Settled(store.Value, "value", into, value => this.ElementValue(value, store.Array.Type));
      if (this.Results) {
        var element = this.Fresh("element");
        into.Add(new RsExpressionStatement(this.Checked(this.WithLocked(global, place => new RsMethodCall(new RsMethodCall(place, "get_mut", [at]), "map", [
          new RsClosure(false, [new RsParameter(element, "")], new RsAssign(new RsUnary("*", new RsPath(element)), "=", value))
        ])), IrTrap.IndexOutOfRange)));
        return;
      }

      into.Add(new RsExpressionStatement(this.WithLocked(global, place => new RsAssign(new RsIndex(place, at) { Type = store.Value.Type }, "=", value))));
    }

    /// <summary>A step of an element of a global array, under one lock: as a statement the element written back, as a value a block that gives the old or the new one.</summary>
    private RsExpression LockedStep(IrStep step, IrArrayLoad load, IrGlobal global) {
      var before = new List<RsStatement>();
      var stepped = this.LockedStep(step, load, global, false, before);
      return before.Count == 0 ? stepped : new RsBlockExpression(new RsBlock(before, stepped)) { Type = load.Type };
    }

    private RsExpression LockedStep(IrStep step, IrArrayLoad load, IrGlobal global, bool statement, List<RsStatement> before) {
      if (this.Results)
        return this.LimitResult("a step of an element of module state behind a lock");

      this.CheckReplaced(global, load.Index);
      var at = this.Settled(load.Index, "index", before, this.Index);
      var stepped = this.WithLocked(global, place => {
        var element = new RsIndex(place, at) { Type = load.Type };
        var write = new RsExpressionStatement(new RsAssign(element, "=", this.Stepped(element, step)));
        if (statement)
          return new RsBlockExpression(new RsBlock([write], null));

        if (!step.Postfix)
          return new RsBlockExpression(new RsBlock([write], element));

        var old = this.Temporary("old");
        return new RsBlockExpression(new RsBlock([new RsLet(old, false, null, element), write], new RsPath(old) { Type = load.Type }));
      });
      return stepped;
    }

  }

}
