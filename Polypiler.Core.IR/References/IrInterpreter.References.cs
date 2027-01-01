using System.Collections.Generic;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>
  /// A bound reference (ADR 0013): the storage of one place, whose array, object, list and index were
  /// evaluated when it was bound. <see cref="Value"/> is the value in the place itself, a struct uncopied.
  /// </summary>
  private abstract class Reference {

    public abstract object Value { get; set; }

  }

  /// <summary>A variable: the cell it lives in, which a closure capturing it shares.</summary>
  private sealed class VariableReference(Cell cell) : Reference {

    public override object Value {
      get => cell.Value!;
      set => cell.Value = value;
    }

  }

  /// <summary>A global of the module.</summary>
  private sealed class GlobalReference(Dictionary<IrGlobal, object> globals, IrGlobal global) : Reference {

    public override object Value {
      get => globals[global];
      set => globals[global] = value;
    }

  }

  /// <summary>An element of an array or of a view, checked when the reference is bound.</summary>
  private sealed class ElementReference(object array, long index) : Reference {

    public override object Value {
      get => LoadElement(array, index);
      set => StoreElement(array, index, value);
    }

  }

  /// <summary>A field of an object, whose reference was checked when the reference was bound.</summary>
  private sealed class ObjectFieldReference(Instance instance, int position) : Reference {

    public override object Value {
      get => instance.Fields[position];
      set => instance.Fields[position] = value;
    }

  }

  /// <summary>A field of a struct in a place: the struct the place holds at each access.</summary>
  private sealed class StructFieldReference(Reference holder, int position) : Reference {

    public override object Value {
      get => ((Record)holder.Value).Fields[position];
      set => ((Record)holder.Value).Fields[position] = value;
    }

  }

  /// <summary>An element of a list: its index is checked when the reference is bound and again at every access, as the list may have shrunk.</summary>
  private sealed class ListElementReference(ListValue list, object index) : Reference {

    public override object Value {
      get => list.Items[ListIndex(list, index)];
      set {
        list.Items[ListIndex(list, index)] = value;
        ++list.Version;
      }
    }

  }

  private sealed partial class Machine {

    /// <summary>Binds a reference to its place: the operands of the place are evaluated and checked once, here.</summary>
    private Reference Bind(IrExpr place, Frame frame) {
      switch (place) {
        case IrLocalRef local:
          frame.Touch(local.Local);
          return new VariableReference(frame.Locals[local.Local]);
        case IrGlobalRef global:
          if (globals[global.Global] is Unmade unmade)
            this.Made(global.Global, unmade);

          return new GlobalReference(globals, global.Global);
        case IrArrayLoad load:
          var array = NotNull(this.Evaluate(load.Array, frame));
          var index = (long)this.Evaluate(load.Index, frame);
          LoadElement(array, index);
          return new ElementReference(array, index);
        case IrFieldLoad load when load.Target.Type.IsObject:
          return new ObjectFieldReference((Instance)NotNull(this.Evaluate(load.Target, frame)), ObjectPosition(load.Field, load.Target.Type));
        case IrFieldLoad load:
          return new StructFieldReference(this.Bind(load.Target, frame), Position(load.Field, load.Target.Type));
        case IrCollection list:
          var items = AsList(this.Evaluate(list.Arguments[0], frame));
          var at = this.Evaluate(list.Arguments[1], frame);
          ListIndex(items, at);
          return new ListElementReference(items, at);
        default:
          return (Reference)frame.Get(((IrRefLoad)place).Reference);
      }
    }

    /// <summary>The reference a parameter passed by reference holds: the one bound by the call, or for a value passed <c>in</c> a new variable of its own.</summary>
    private static object Parameter(IrLocal parameter, object argument)
      => !parameter.IsReference || argument is Reference ? argument : new VariableReference(new Cell(argument));

    /// <summary>The reference a reference parameter or local holds.</summary>
    private static Reference Through(IrLocal reference, Frame frame) => (Reference)frame.Get(reference);

  }

}
