using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The module's initializer (#2579): a property of the file, an object or a companion whose initializer
/// is not static - it creates an object, calls a method, reads a field, needs statements before it, or
/// reads such a property - is a global the initializer of the module assigns, in source order, once
/// every static global has its value (<c>IrModule.Initializer</c>, docs/reference/module-state.md).
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The statements of the module's initializer, in source order.</summary>
  private readonly List<IrStmt> _initialization = [];

  /// <summary>The locals the statements of the module's initializer declare.</summary>
  private readonly List<IrLocal> _initializationLocals = [];

  /// <summary>The globals the module's initializer assigns, which a static initializer cannot read.</summary>
  private readonly HashSet<IrGlobal> _initialized = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a value has to be computed by the module's initializer rather than by a static initializer of its global.</summary>
  private bool NeedsInitializer(IrExpr value)
    => this._pending.Count > 0 || IrTree.Nodes(value).Any(node => node is IrNew or IrMethodCall or IrFieldLoad or IrInvoke
      || node is IrGlobalRef { Global: var global } && this._initialized.Contains(global));

  /// <summary>
  /// The global of a property the module's initializer assigns: the statements before the value and the
  /// assignment join the initializer. An array global holds one array for its whole life, so it is created
  /// by its static initializer with the length of the array the value makes, which the initializer copies
  /// in; any other starts at its default.
  /// </summary>
  private IrGlobal InitializedGlobal(string name, IrType type, IrExpr value, KProperty property, IrVisibility visibility = IrVisibility.Public) {
    var statements = new List<IrStmt>();
    this.Flush(statements);
    IrGlobal global;
    if (type.IsArray) {
      if (value is not IrLocalRef { Local: var array } || statements.OfType<IrDeclare>().FirstOrDefault(declare => declare.Local == array)?.Initializer is not IrNewArray { Length: IrConst } created
        || created.Type.Element is not { IsNumeric: true })
        throw Refuse(KotlinFrontend.Function, property, $"the initializer of the property '{property.Name}' makes an array whose length is no constant, which the module's initializer cannot copy into its global");

      global = new IrGlobal(name, type, created) { Visibility = visibility };
      statements.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void,
        [value, new IrConst(IrType.I32, 0), new IrGlobalRef(global), new IrConst(IrType.I32, 0), new IrArrayLength(value)])));
    } else {
      global = new IrGlobal(name, type, type.IsString ? new IrStrConst("") : null) { Visibility = visibility };
      statements.Add(new IrGlobalAssign(global, value));
    }

    this._initialization.AddRange(statements);
    this._initializationLocals.AddRange(this._locals);
    this._initialized.Add(global);
    return global;
  }

  /// <summary>The module's initializer, a private function nothing calls; <see langword="null"/> where no property needs one.</summary>
  private IrFunction? ModuleInitializer()
    => this._initialization.Count == 0 ? null
      : new IrFunction(this.TakeName("kotlin_initialize"), false, IrType.Void, [], [.. this._initializationLocals.Distinct()], new IrBlock(this._initialization));
}
