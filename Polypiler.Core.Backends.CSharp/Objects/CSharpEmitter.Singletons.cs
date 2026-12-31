using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// Classes with one instance (<see cref="IrClassType.Instance"/>, #2598): a sealed class whose only
/// constructor is private and whose instance is its own <c>static readonly</c> field <c>Instance</c>,
/// as visible as the class. C# makes the field when the class is first used, so it holds the instance
/// before anything reads it, as the module's initializer makes it first in the IR; the initializer
/// no longer makes it.
/// </summary>
public static partial class CSharpEmitter {

  /// <summary>The module without the statements of its initializer that make the instances of its classes, which the classes make themselves; an initializer left empty is dropped.</summary>
  private static IrModule WithoutInstances(IrModule module) {
    var instances = module.Types.OfType<IrClassType>().Select(type => type.Instance).OfType<IrGlobal>().ToHashSet();
    if (instances.Count == 0 || module.Functions.FirstOrDefault(function => function.Name == module.Initializer) is not { } initializer)
      return module;

    var rest = initializer.Body.Statements.SkipWhile(statement => statement is IrGlobalAssign assignment && instances.Contains(assignment.Global)).ToList();
    if (rest.Count == 0)
      return module with { Functions = [.. module.Functions.Where(function => function != initializer)], Initializer = null };

    return module with { Functions = [.. module.Functions.Select(function => function == initializer ? function with { Body = new IrBlock(rest) } : function)] };
  }

  private sealed partial class Writer {

    /// <summary>The class whose static member a global is: one of its static fields or its instance; <see langword="null"/> for a global of the static class.</summary>
    private IrClassType? OwnerOf(IrGlobal global)
      => this._module.Types.OfType<IrClassType>().FirstOrDefault(type => type.StaticFields.Contains(global) || type.Instance == global);

    /// <summary>
    /// The members of the value of a class of the source language (<see cref="IrClassType.Equality"/>,
    /// <see cref="IrClassType.Text"/>, #2599): <c>Equals(T)</c>, which calls the equality once the other
    /// is no <c>null</c>, <c>Equals(object)</c> and <c>GetHashCode()</c> of the fields the equality
    /// compares, or which calls the hash where the class has one; <c>ToString()</c>, which calls the text. There are no operators: <c>==</c> stays identity,
    /// as Kotlin's <c>===</c>.
    /// </summary>
    private IEnumerable<CsMember> ValueMembers(IrClassType type, string name) {
      CsInvocation Calling(string function, params CsExpression[] arguments) => new(this.Qualified(this._members[function]), arguments);
      if (type.Equality is { } equality) {
        var other = new CsPrefixUnary("!", new CsInvocation(CSharpFragments.Expression(Base + "Object.ReferenceEquals"), [new CsName("other"), new CsNullLiteral()]));
        yield return Method(["public"], "bool", "Equals", [new CsParameter(new CsType(name), "other")],
          new CsReturn(new CsBinary(other, "&&", Calling(equality, new CsName("this"), new CsName("other")))));
        yield return Method(["public", "override"], "bool", "Equals", [new CsParameter(new CsType("object"), "obj")], new CsReturn(new CsBinary(
          new CsIsType(new CsName("obj"), new CsType(name)), "&&", new CsInvocation(Of("this", "Equals"), [new CsCast(new CsType(name), new CsName("obj"))]))));
        if (type.Hash is null && this.JavaKeys.Contains(type))
          yield return this.JavaHashCode(type);
        else if (type.Hash is null)
          yield return Method(["public", "override"], "int", "GetHashCode", [], [.. this.HashCode([.. type.EqualityFields.Select(field => (this.TypeName(field.Type), this.MemberNames(type)[field]))])]);
      }

      if (type.Hash is { } hash)
        yield return Method(["public", "override"], "int", "GetHashCode", [], new CsReturn(Calling(hash, new CsName("this"))));

      if (type.Text is { } text)
        yield return Method(["public", "override"], "string", "ToString", [], new CsReturn(Calling(text, new CsName("this"))));
    }

    /// <summary>The classes whose objects are keys of a map or a set in the JVM's order, or fields of one, made at the first use.</summary>
    private HashSet<IrClassType>? _javaKeys;

    /// <summary>
    /// The classes of the keys of the maps and sets in the JVM's order (#2817), and the classes of their equality's fields, whose
    /// <c>GetHashCode</c> is the Java hash <c>JavaSlots</c> orders them by.
    /// </summary>
    private HashSet<IrClassType> JavaKeys {
      get {
        if (this._javaKeys is { } made)
          return made;

        var keys = new HashSet<IrClassType>(ReferenceEqualityComparer.Instance);
        void Add(IrType type) {
          if (type.ClassType is { } owner && keys.Add(owner))
            foreach (var compared in owner.EqualityFields)
              Add(compared.Type);
        }

        void Note(IrType type) {
          if (type.IsCollection && type.Order == MapOrder.JavaHash)
            Add(type.Key ?? type.Element!);

          foreach (var inner in new[] { type.Element, type.Key, type.Underlying })
            if (inner is not null)
              Note(inner);
        }

        foreach (var function in this._module.Functions) {
          foreach (var local in function.Parameters.Concat(function.Locals))
            Note(local.Type);

          Note(function.ReturnType);
          foreach (var node in IrTree.Nodes(function.Body))
            Note(node.Type);
        }

        foreach (var declared in this._module.Types.OfType<IrClassType>())
          foreach (var held in declared.Fields)
            Note(held.Type);

        foreach (var global in this._module.Globals)
          Note(global.Type);

        return this._javaKeys = keys;
      }
    }

    /// <summary>
    /// <c>GetHashCode()</c> as Kotlin's generated <c>hashCode</c> computes it (#2817): <c>31 * h + hash(field)</c> from 0 over the
    /// equality's fields, each by its Java hash - <c>String.hashCode</c>, a <c>boolean</c>'s, a <c>long</c>'s, an integer itself, an
    /// object's own <c>GetHashCode</c>.
    /// </summary>
    private CsMember JavaHashCode(IrClassType type) {
      var body = new System.Text.StringBuilder("public override int GetHashCode() {\n  unchecked {\n    int hash = 0;\n");
      foreach (var field in type.EqualityFields) {
        var name = "this." + this.MemberNames(type)[field];
        if (field.Type.IsString) {
          body.Append($"    {{\n      int text = 0;\n      for (int index = 0; index < {name}.Length; ++index) {{\n        text = 31 * text + {name}[index];\n      }}\n      hash = 31 * hash + text;\n    }}\n");
          continue;
        }

        var part = field.Type.IsObject ? $"{name}.GetHashCode()"
          : field.Type.Representation == IrType.Bool ? $"({name} ? 1231 : 1237)"
          : field.Type.Representation == IrType.I64 ? $"(int)({name} ^ (long)((ulong){name} >> 32))"
          : $"(int){name}";
        body.Append($"    hash = 31 * hash + {part};\n");
      }

      body.Append("    return hash;\n  }\n}");
      return CSharpFragments.Member(body.ToString());
    }

    /// <summary>The field of the instance of a class with one, <c>static readonly T Instance = new T();</c>, as visible as the class.</summary>
    private CsField InstanceField(IrClassType type, IrGlobal instance, Dictionary<string, IrFunction> functions) {
      var constructor = type.Constructors.First(constructor => functions[constructor.Function].Parameters.Count == 1);
      return new CsField([TypeVisibility(type.Visibility), "static", "readonly"], new CsType(this.TypeName(instance.Type)), this.MemberNames(type)[instance],
        this.Stored(new IrNew(IrType.Object(type), constructor, [])));
    }

  }

}
