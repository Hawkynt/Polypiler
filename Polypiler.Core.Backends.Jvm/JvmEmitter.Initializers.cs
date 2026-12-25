using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The first values of the globals (#3184). All of them in <c>&lt;clinit&gt;</c> may exceed the 65,535 bytes a method
/// holds (JVMS §4.7.3), so an array of integer constants is decoded like a constant table, and a large value of
/// another shape is made by a method of its own.
/// </content>
public static partial class JvmEmitter {

  /// <summary>The fewest expression nodes of a first value that gets a method of its own; a node takes about six bytes.</summary>
  private const int OwnMethodNodes = 256;

  private sealed partial class ModuleEmitter {

    /// <summary>
    /// Whether the first value is made by a method of its own. An array of constants never is: the JVM frontend reads
    /// its elements in <c>&lt;clinit&gt;</c>.
    /// </summary>
    private static bool HasOwnMethod(IrExpr first)
      => !(first is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements } && elements.All(element => element is IrConst or IrStrConst))
        && IrTree.Nodes(first).Skip(OwnMethodNodes - 1).Any();

    /// <summary>Pushes the first value of a global, in the class initializer.</summary>
    private void EmitFirstValue(MethodContext initializer, IrGlobal global, IrExpr first) {
      if (!HasOwnMethod(first)) {
        initializer.EmitExpr(first);
        return;
      }

      var name = "$init_" + this._globalFieldNames[global];
      var descriptor = this._names.MethodDescriptor([], global.Type);
      var maker = new MethodContext(this, this._pool, [], global.Type) { MakesFirstValues = true };
      maker.EmitStmt(new IrReturn(first));
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, descriptor, maker.Code.Build()));
      initializer.Code.EmitInvoke(JvmOpcode.Invokestatic, this._internalClassName, name, descriptor, 0, this._names.VerificationType(global.Type, this._pool));
    }

    private sealed partial class MethodContext {

      /// <summary>Whether the code runs once, when the class loads: its arrays of integer constants are decoded from strings.</summary>
      public bool MakesFirstValues { get; init; }

    }

  }

}
