using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The module with every private table nothing writes as a constant of it (#3038), <c>static MAGIC: [u8; 4] = [83, 90, 68, 68];</c>,
    /// read by <c>MAGIC[i]</c> and lent as <c>&amp;MAGIC</c>: a static behind a <c>Mutex</c> takes its lock for every element, and a
    /// function the table is lent to would be given a copy. A table of numbers or truth values is one where its first value is known
    /// and every use of it in the module, and of a variable that only names it, reads it (<see cref="NamesOf"/>). One the source
    /// exports stays behind its lock, as an importer may write its elements (#3783).
    /// </summary>
    private IrModule ConstantTables(IrModule module) {
      var assigned = module.Functions.SelectMany(function => IrClosures.Within(function.Body)).OfType<IrGlobalAssign>().Select(assign => assign.Global).ToHashSet();
      var named = module.Globals.Where(global => global.Initializer is not null).SelectMany(global => IrTree.Nodes(global.Initializer!)).OfType<IrGlobalRef>().Select(reference => reference.Global).ToHashSet();
      bool Candidate(IrGlobal global) => !global.IsPublic && !global.IsVolatile && !assigned.Contains(global) && !named.Contains(global) && IsLocked(global)
        && global.Type is { IsArray: true, IsVolatile: false, Element: { } element } && TypeName(element) is not null;
      var candidates = module.Globals.Where(Candidate).ToList();
      if (candidates.Count == 0)
        return module;

      this._arrays = ArrayOwnership.Of(module);
      var tables = new Dictionary<IrGlobal, IrModuleConst>();
      var variables = new Dictionary<IrLocal, IrModuleConst>(ReferenceEqualityComparer.Instance);
      foreach (var global in candidates) {
        if (this.KnownElements(global) is not { } values || NamesOf(global) is not { } names)
          continue;

        var table = new IrModuleConst(global.Name, global.Type, values);
        tables[global] = table;
        foreach (var name in names)
          variables[name] = table;
        this._constants[global.Name] = this._globals[global.Name];
        this._globalLengths[global.Name] = values.Count;
      }

      if (tables.Count == 0)
        return module;

      IrExpr Constant(IrExpr node) => node switch {
        IrGlobalRef { Global: var global } when tables.TryGetValue(global, out var table) => new IrConstRef(table),
        IrLocalRef { Local: var local } when variables.TryGetValue(local, out var table) => new IrConstRef(table),
        _ => node
      };
      return module with {
        Constants = [.. module.Constants, .. tables.Values],
        Globals = [.. module.Globals.Where(global => !tables.ContainsKey(global))],
        Functions = [.. module.Functions.Select(function => AliasSpecialization.Rewrite(Undeclared(function.Body), Constant, true) is var body && ReferenceEquals(body, function.Body) ? function
          : function with { Body = body, Locals = [.. function.Locals.Where(local => !variables.ContainsKey(local))] })]
      };

      // The variables that only name the table, all of which only read it, or null where anything may write it or keep it.
      List<IrLocal>? NamesOf(IrGlobal global) {
        var names = new List<IrLocal>();
        foreach (var function in module.Functions) {
          if (!IrTree.Nodes(function.Body).Any(node => node is IrGlobalRef { Global: var other } && other == global))
            continue;
          var own = OnlyNames(function, global);
          if (!this.OnlyLent(function, node => node is IrGlobalRef { Global: var other } && other == global || node is IrLocalRef { Local: var local } && own.Contains(local)))
            return null;
          names.AddRange(own);
        }

        return names;
      }

      IrBlock Undeclared(IrBlock block) {
        if (variables.Count == 0)
          return block;
        var statements = block.Statements.Where(statement => statement is not IrDeclare { Local: var local } || !variables.ContainsKey(local)).Select(statement => {
          if (statement is IrBlock inner)
            return Undeclared(inner);
          var blocks = IrTree.Blocks(statement);
          var rewritten = blocks.Select(Undeclared).ToList();
          return rewritten.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rewritten);
        }).ToList();
        return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
      }
    }

    /// <summary>The elements a table starts with, where the initializer lists them or the interpreter computed them; no table of zeros a length makes.</summary>
    private List<long>? KnownElements(IrGlobal global) {
      var first = global.Initializer is null || IsFirstValue(global.Initializer) ? global.Initializer : (this._folded ??= Folded(this._source)).GetValueOrDefault(global.Name);
      return first is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: { Count: > 0 } listed } && listed.All(element => element is IrConst) ? [.. listed.Select(element => ((IrConst)element).Value)] : null;
    }

    /// <summary>The variables of a function that are declared with a table and are never given another value, <c>var s = Sbox;</c>; none a closure captures.</summary>
    private static HashSet<IrLocal> OnlyNames(IrFunction function, IrGlobal global) {
      var statements = IrClosures.Within(function.Body).ToList();
      var nodes = statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).ToList();
      var changed = statements.OfType<IrAssign>().Select(assign => assign.Local)
        .Concat(nodes.OfType<IrBind>().Select(bind => bind.Local))
        .Concat(nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures))
        .Concat(function.Parameters).ToHashSet();
      return [.. statements.OfType<IrDeclare>().GroupBy(declare => declare.Local)
        .Where(declared => declared.Count() == 1 && !declared.Key.IsReference && !changed.Contains(declared.Key) && declared.First().Initializer is IrGlobalRef { Global: var named } && named == global)
        .Select(declared => declared.Key)];
    }

    /// <summary>
    /// Whether a function only reads a table where it names it: an element, the length, the source of a copy, a view that cannot write
    /// or is only copied, and an argument of a function of the module that only reads its parameter; a choice of the table and
    /// another array is read where the choice is. Any other use - a store, a step, a field, a variable with other values, a
    /// result, a list, a method of an object - may write it or keep it.
    /// </summary>
    private bool OnlyLent(IrFunction function, Func<IrExpr, bool> names) {
      var expressions = IrClosures.Within(function.Body).Where(statement => statement is not IrDeclare { Initializer: { } named, Local: var local } || !names(named) || !names(new IrLocalRef(local)))
        .SelectMany(IrTree.Expressions).ToList();
      var copied = expressions.SelectMany(IrTree.Nodes).OfType<IrIntrinsic>().Where(node => node.Op == IrIntrinsicOp.ViewToArray).Select(node => node.Arguments[0]).ToHashSet(ReferenceEqualityComparer.Instance);
      bool Gives(IrExpr value) => names(value) || value is IrConditional choice && (Gives(choice.WhenTrue) || Gives(choice.WhenFalse));
      bool Reads(IrExpr node, IrExpr operand, int position) => node switch {
        IrArrayLoad or IrArrayLength or IrConditional => true,
        IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } => position == 0,
        IrIntrinsic { Op: IrIntrinsicOp.ViewOf } view => !view.Type.IsWritableSequence || copied.Contains(view),
        IrCall call => this._arrays.TryGetValue(call.Function, out var facts) && !facts.MutableParameters.Contains(position) && !facts.ResultParameters.Contains(position)
          && this._module.Functions.FirstOrDefault(other => other.Name == call.Function) is { } callee
          && this.OnlyRead(value => value is IrLocalRef { Local: var parameter } && parameter == callee.Parameters[position], [callee], [(call.Function, position)]),
        _ => false
      };
      return expressions.All(expression => !Gives(expression) && IrTree.Nodes(expression).All(node
        => node is not IrStep { Target: IrArrayLoad { Array: var stepped } } || !Gives(stepped))
        && IrTree.Nodes(expression).All(node => IrTree.Operands(node).Select((operand, position) => !Gives(operand) || Reads(node, operand, position)).All(read => read)));
    }

  }

}
