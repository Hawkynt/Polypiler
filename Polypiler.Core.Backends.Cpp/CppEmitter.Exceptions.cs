using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>The exceptions of the module (#4095).</summary>
    private CppExceptions _exceptions = null!;

    /// <summary>Names the constructors and the fields of the exception classes; a field gives way to those of the classes above and to <c>what</c>.</summary>
    private void PrepareExceptions() {
      foreach (var type in this._exceptions.Classes) {
        foreach (var constructor in type.Constructors)
          this._classFunctionOwners[constructor.Function] = type;

        var taken = this._memberNames[type] = new HashSet<string>(StringComparer.Ordinal) { this._typeNames[type], "what" };
        if (this._memberNames.TryGetValue(type.Base!, out var inherited))
          taken.UnionWith(inherited);
        foreach (var field in type.Fields) {
          var name = CppNaming.Free(CppNaming.Identifier(field.Name, "field"), taken.Contains);
          taken.Add(name);
          this._fieldNames[field] = name;
        }
      }
    }

    private void EmitHeaderExceptions(StringBuilder text) {
      foreach (var type in this._exceptions.Classes) {
        this._headerIncludes.Add("<stdexcept>");
        this._headerIncludes.Add("<string>");
        var name = this._typeNames[type];
        var above = this.HeldException(type.Base!, inHeader: true);
        text.Append("class ").Append(name).Append(" : public ").Append(above).Append(" {\npublic:\n");
        if (this._exceptions.IsPlain(type)) {
          text.Append("  explicit ").Append(name).Append("(const std::string& msg) : ").Append(above).Append("(msg) {}\n");
          text.Append("  ").Append(name).Append("() : ").Append(above).Append('(').Append(CppNaming.Literal(CppExceptions.DefaultMessage(type))).Append(") {}\n");
        } else {
          foreach (var field in type.Fields)
            text.Append("  ").Append(this.CppType(field.Type, inHeader: true, this._forms.Of(field))).Append(' ').Append(this._fieldNames[field]).Append("{};\n");
          if (type.Fields.Count > 0)
            text.Append('\n');
          foreach (var constructor in type.Constructors.Select(constructor => this._functionMap[constructor.Function]))
            text.Append("  ").Append(constructor.Parameters.Count == 2 ? "explicit " : "").Append(this.FormatConstruction(name, constructor)).Append(";\n");
        }

        text.Append("};\n\n");
      }
    }

    private void EmitExceptionDefinitions(StringBuilder text) {
      foreach (var type in this._exceptions.Classes.Where(type => !this._exceptions.IsPlain(type))) {
        this._currentClass = type;
        foreach (var constructor in type.Constructors)
          this.EmitCtorDefinition(type, this._typeNames[type], this._functionMap[constructor.Function], text);
        this._currentClass = null;
      }
    }

    /// <summary>What a constructor of an exception class gives the one it calls, and its other statements.</summary>
    private (string Initializer, IrBlock Body) SplitExceptionConstructor(IrClassType type, IrFunction constructor) {
      var (index, call) = CppExceptions.FirstCall(constructor)!.Value;
      var arguments = call.Arguments.Skip(1).ToList();
      var called = this._classFunctionOwners.GetValueOrDefault(call.Function);
      var initializer = called is not null && !this._exceptions.IsPlain(called)
        ? this.EmitWithArguments(call.Function, 1, arguments, call.Type, passed => $"{this._typeNames[called]}({passed})", isMade: true)
        : $"{this.HeldException(type.Base!, inHeader: false)}({(arguments.Count == 0 ? CppNaming.Literal(CppExceptions.DefaultMessage(type)) : this.EmitMessage(arguments[0]))})";
      return ($" : {initializer}", new IrBlock([.. constructor.Body.Statements.Where((_, position) => position != index)]) { Origins = constructor.Body.Origins });
    }

    /// <summary>The class C++ keeps and makes an exception as: <c>std::exception</c> itself holds no message.</summary>
    private string HeldException(IrClassType type, bool inHeader) {
      if (type != IrExceptionClass.Exception)
        return this.ExceptionCppType(type, inHeader);

      (inHeader ? this._headerIncludes : this._sourceIncludes).Add("<stdexcept>");
      return "std::runtime_error";
    }

    private bool IsSelf(IrExpr target) => target is IrLocalRef read && ReferenceEquals(read.Local, this._currentThis);

    private string EmitExceptionMember(IrExpr target, string member) => this.IsSelf(target) ? $"this->{member}" : CppText.Member(this.EmitExpr(target), member);

    private string EmitExceptionFieldLoad(IrFieldLoad load) {
      if (load.Field != IrExceptionClass.Message)
        return this.EmitExceptionMember(load.Target, this._fieldNames[load.Field]);

      this._sourceIncludes.Add("<string>");
      var message = this.EmitExceptionMember(load.Target, "what()");
      return this._isWide ? $"{this.Helper(CppHelpers.ToUtf16)}({message})" : $"std::string({message})";
    }

    /// <summary>A test of the class of an exception a variable names or holds; one the type of the variable answers is a constant.</summary>
    private string EmitExceptionTest(IrTypeTest test) {
      var target = test.Target.ClassType!;
      var value = this.EmitAlone(test.Value);
      if (test.Value.Type.ClassType!.DerivesFrom(target))
        return $"(static_cast<void>({value}), true)";

      this._sourceIncludes.Add("<typeinfo>");
      return $"(dynamic_cast<const {this.ExceptionCppType(target, inHeader: false)}*>(&{CppText.Operand(value)}) != nullptr)";
    }

    /// <summary>An exception as one of another class: <c>dynamic_cast</c> of a reference throws <c>std::bad_cast</c> for an exception of none such.</summary>
    private string EmitExceptionCast(IrCast cast) {
      if (cast.Value.Type.ClassType!.DerivesFrom(cast.Type.ClassType!))
        return this.EmitExpr(cast.Value);

      this._sourceIncludes.Add("<typeinfo>");
      var root = cast.Value;
      while (root is IrCast inner)
        root = inner.Value;
      var isChanged = root is IrLocalRef read && this._exceptions.IsChanged(this.FunctionName, read.Local);
      return $"dynamic_cast<{(isChanged ? "" : "const ")}{this.ExceptionCppType(cast.Type.ClassType!, inHeader: false)}&>({this.EmitAlone(cast.Value)})";
    }

    private string EmitThrow(object node, IrExpr exception) => this._exceptions.Rethrows(node) ? "throw" : $"throw {this.EmitAlone(exception)}";

    private string EmitExceptionConstruction(IrNew creation) {
      var type = creation.Type.ClassType!;
      if (type == IrExceptionClass.InvalidCastException) {
        this._sourceIncludes.Add("<typeinfo>");
        return "std::bad_cast()";
      }

      this._sourceIncludes.Add("<stdexcept>");
      var name = this.HeldException(type, inHeader: false);
      if (!type.IsLibrary && !this._exceptions.IsPlain(type))
        return this.EmitWithArguments(creation.Constructor.Function, 1, creation.Arguments, creation.Type, arguments => $"{name}({arguments})");

      return $"{name}({(creation.Arguments.Count == 0 ? CppNaming.Literal(type.IsLibrary ? IrExceptionClass.DefaultMessage(type) : CppExceptions.DefaultMessage(type)) : this.EmitMessage(creation.Arguments[0]))})";
    }

    /// <summary>The message of an exception. One of the library holds a <c>std::string</c>: the message in UTF-8 where the strings are wide.</summary>
    private string EmitMessage(IrExpr message) {
      if (this._isWide)
        return message is IrStrConst known && (known.Value.All(char.IsAscii) || this._carried.Contains(known)) ? CppNaming.Literal(Utf8Bytes(known.Value)) : this.Utf8(CppText.Alone(this.EmitText(message)), isExact: true);

      return message is IrStrConst text ? this.EmitLiteral(text) : CppText.Alone(this.EmitHeld(message));
    }

    private string ExceptionCppType(IrClassType cls, bool inHeader) {
      var includes = inHeader ? this._headerIncludes : this._sourceIncludes;
      if (!cls.IsLibrary)
        return this._typeNames[cls];

      if (cls == IrExceptionClass.InvalidCastException) {
        includes.Add("<typeinfo>");
        return "std::bad_cast";
      }

      includes.Add("<stdexcept>");
      return cls.Name switch {
        "Exception" => "std::exception",
        "OverflowException" => "std::overflow_error",
        "DivideByZeroException" => "std::domain_error",
        "IndexOutOfRangeException" or "ArgumentOutOfRangeException" or "KeyNotFoundException" => "std::out_of_range",
        "ArgumentException" or "FormatException" => "std::invalid_argument",
        "InvalidOperationException" or "AssertionException" => "std::logic_error",
        _ => "std::runtime_error"
      };
    }

  }

}
