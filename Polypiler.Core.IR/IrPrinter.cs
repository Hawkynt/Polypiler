using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Polypiler.Core.IR;

/// <summary>
/// The lowered IR as stable text (#3429): every declaration, constant, global and function of a module, in
/// the module's order, one statement a line and the blocks indented by two spaces. A local is <c>%name</c>,
/// a global <c>@name</c>, a constant of the module <c>#name</c>; every other node is its kind followed by
/// its attributes in brackets and its operands in parentheses, so that two modules of equal text compute
/// the same answers. Nothing an unrelated change moves is written: no hash code, no object identity and
/// no origin in the source, whose lines shift when a line above them changes.
/// </summary>
public static class IrPrinter {

  /// <summary>Writes a module as text.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The text, its lines ended by LF.</returns>
  /// <exception cref="System.Diagnostics.UnreachableException">A node is of a kind the printer has no form for.</exception>
  public static string Print(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var printer = new Printer();
    printer.Module(module);
    return printer.Text;
  }

  private sealed class Printer {

    private readonly StringBuilder _text = new();
    private readonly List<IrGenericTemplate> _templates = [];
    private readonly HashSet<IrGenericTemplate> _known = new(ReferenceEqualityComparer.Instance);
    private int _indent;

    public string Text => this._text.ToString();

    public void Module(IrModule module) {
      this.Line($"module {module.Name}");
      foreach (var caveat in module.Caveats)
        this.Line($"caveat {Quoted(caveat)}");

      if (module.DynamicSemantics is { } language)
        this.Line($"semantics {language}");

      this.Line($"aliasing {module.Aliasing}");
      if (module.StandardStreams != IrTextEncoding.Utf8)
        this.Line($"streams {module.StandardStreams}");

      if (module.Initializer is { } initializer)
        this.Line($"initializer {initializer}");

      foreach (var source in module.Sources)
        this.Line($"source {Quoted(source.Repository)} {Quoted(source.Commit)} {Quoted(source.Path)} {Quoted(source.Sha256)} {Quoted(source.Dialect)}");

      foreach (var (function, implementation) in module.Implementations)
        this.Line($"implementation {function} = {implementation}");

      foreach (var inlined in module.Inlined)
        this.Line($"inlined {inlined}");

      foreach (var scope in module.ScopeFunctions)
        this.Line($"scope-function {scope.Scope} {scope.Name} {scope.Class}{(scope.IsLifted ? " lifted" : "")}{(scope.Effects is { } effects ? $" effects {effects}" : "")}");

      foreach (var clone in module.Clones)
        this.Line($"clone {clone.Function} of {clone.Origin} key {Quoted(clone.Key)} size {clone.Size}");

      foreach (var declaration in module.Types) {
        this.Blank();
        this.Declaration(declaration);
      }

      foreach (var constant in module.Constants) {
        this.Blank();
        this.Constant(constant);
      }

      foreach (var global in module.Globals) {
        this.Blank();
        this.Global("global", global);
      }

      foreach (var foreign in module.ForeignFunctions) {
        this.Blank();
        this.Foreign(foreign);
      }

      foreach (var function in module.Functions) {
        this.Blank();
        this.Function("function", function);
      }

      // A template is written once, after the functions, in the order they first name it.
      for (var index = 0; index < this._templates.Count; ++index) {
        var template = this._templates[index];
        this.Blank();
        this.Line($"template {template.Function.Name} [{Listed(template.Parameters)}]");
        this.Nested(() => {
          foreach (var (callee, call) in template.Calls.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            this.Line($"calls {callee} = {call.Origin}<{Listed(call.Arguments)}>");

          this.Function("function", template.Function);
        });
      }
    }

    private void Declaration(IrTypeDeclaration declaration) {
      switch (declaration) {
        case IrStructType structure:
          this.Line($"struct {structure.Name}{Flag(structure.IsEquatable, "equatable")}{Flag(!structure.IsDefined, "undefined")}{Nesting(structure)}");
          this.Nested(() => {
            if (structure.Layout is { } layout)
              this.Line($"layout {layout.Kind} pack {layout.Pack} size {layout.Size} offsets [{string.Join(", ", layout.Offsets.Select(Number))}]");

            if (structure.Overlay is { } overlay)
              this.Line($"overlay {overlay.ByteOrder} size {overlay.Size} counts [{string.Join(", ", overlay.Counts.Select(Number))}]");

            if (structure.Packing is { } packing)
              this.Line($"packing {packing.Unit} {packing.Order} [{string.Join(", ", packing.Placements.Select(placement => $"{placement.Unit}:{placement.Offset}:{placement.Width}"))}]");

            this.Fields(structure);
          });
          break;
        case IrEnumType named:
          this.Line($"enum {named.Name}: {named.Underlying}{Flag(named.IsFlags, "flags")}{Flag(named.IsPublic, "public")}{Nesting(named)}");
          this.Nested(() => {
            foreach (var member in named.Members)
              this.Line($"member {member.Name} = {Number(member.Value)}");
          });
          break;
        case IrClassType type:
          this.Line($"{(type.IsShape ? "shape" : "class")} {type.Name} {type.Visibility}{Flag(type.IsSealed, "sealed")}{Flag(type.IsAbstract, "abstract")}{Flag(type.IsRecord, "record")}"
            + $"{Flag(!type.IsDefined, "undefined")}{(type.Builtin is { } builtin ? $" builtin {builtin}" : "")}{Nesting(type)}");
          this.Nested(() => this.Class(type));
          break;
        case IrInterfaceType type:
          this.Line($"interface {type.Name} {type.Visibility}{Flag(type.IsDisposable, "disposable")}{Nesting(type)}");
          this.Nested(() => {
            foreach (var inherited in type.BaseInterfaces)
              this.Line($"extends {inherited.Name}");

            this.Methods(type.Methods);
            this.Properties(type.Properties);
          });
          break;
        default:
          throw IrTree.Unknown(declaration);
      }
    }

    private void Class(IrClassType type) {
      if (type.HasHierarchy) {
        if (type.Base is { } @base)
          this.Line($"base {@base.Name}");

        foreach (var implemented in type.Interfaces)
          this.Line($"implements {implemented.Name}");
      }

      if (type.Origin is { } origin)
        this.Origin(origin);

      if (type.IsDefined)
        this.Fields(type);

      foreach (var constructor in type.Constructors)
        this.Line($"constructor {constructor.Function} {constructor.Visibility}{Flag(constructor.SkipsBase, "skips-base")}");

      this.Methods(type.Methods);
      this.Properties(type.Properties);
      foreach (var global in type.StaticFields)
        this.Line($"static @{global.Name}");

      if (type.Instance is { } instance)
        this.Line($"instance @{instance.Name}");

      if (type.HasValue)
        this.Line($"value equality {Quoted(type.Equality ?? "")} fields [{string.Join(", ", type.EqualityFields.Select(field => field.Name))}] text {Quoted(type.Text ?? "")}");
    }

    private void Fields(IrTypeDeclaration declaration) {
      foreach (var field in declaration.Fields)
        this.Line($"field {field.Name}: {field.Type} {field.Visibility}{Flag(field.IsReadOnly, "readonly")}{Flag(field.IsVolatile, "volatile")}");
    }

    private void Methods(IReadOnlyList<IrMethod> methods) {
      foreach (var method in methods)
        this.Line($"method {method.Name} = {method.Function} {method.Visibility} {method.Kind} {method.Dispatch}{Flag(method.IsStatic, "static")}{Flag(method.IsSealedOverride, "sealed")}"
          + $"{Flag(method.IsSpecialisation, "specialisation")}{(method.Overrides is { } overridden ? $" overrides {overridden.Function}" : "")}"
          + $"{(method.Implements.Count > 0 ? $" implements {string.Join(", ", method.Implements.Select(implemented => implemented.Function))}" : "")}");
    }

    private void Properties(IReadOnlyList<IrProperty> properties) {
      foreach (var property in properties)
        this.Line($"property {property.Name}: {property.Type} {property.Visibility}{(property.BackingField is { } field ? $" backing {field.Name}" : "")}"
          + $"{(property.Getter is { } getter ? $" get {getter.Function}" : "")}{(property.Setter is { } setter ? $" set {setter.Function}" : "")}"
          + $"{Flag(property.HasSetter, "has-setter")}{Flag(property.IsInitOnly, "init")}");
    }

    private static string Nesting(IrTypeDeclaration declaration)
      => declaration.Nesting is { } nesting ? $" nested {nesting.Name}{(nesting.Outer is { } outer ? $" in {outer.Name}" : "")}" : "";

    private void Origin(IrGenericOrigin origin) {
      this.Line($"origin {origin.Name}<{string.Join(", ", origin.TypeParameters)}> = <{Listed(origin.TypeArguments)}>");
      this.Nested(() => {
        foreach (var constraint in origin.Constraints)
          this.Line($"constraint {constraint.Parameter} {constraint.Kind}{(constraint.Interface is { } type ? $" {type}" : "")}");

        if (origin.Template is { } template) {
          this.Known(template);
          this.Line($"template {template.Function.Name}");
        }

        if (origin.ClassTemplate is { IsDefined: true } generic) {
          foreach (var member in generic.Members)
            this.Known(member);

          this.Line($"class-template {generic.Class!.Name} [{Listed(generic.Parameters)}] members [{string.Join(", ", generic.Members.Select(member => member.Function.Name))}]");
        }
      });
    }

    private void Known(IrGenericTemplate template) {
      if (this._known.Add(template))
        this._templates.Add(template);
    }

    private void Constant(IrModuleConst constant) {
      this.Line($"const #{constant.Name}: {constant.Type}{Flag(constant.IsPublic, "public")}{Flag(constant.IsValue, "value")}");
      this.Nested(() => {
        var element = constant.Type.Element ?? constant.Type;
        if (constant.Values.Count > 0)
          this.Line($"values [{string.Join(", ", constant.Values.Select(value => Value(element, value)))}]");

        if (constant.Strings.Count > 0)
          this.Line($"strings [{string.Join(", ", constant.Strings.Select(Quoted))}]");
      });
    }

    private void Global(string keyword, IrGlobal global) {
      this._text.Append(' ', this._indent).Append(keyword).Append(" @").Append(global.Name).Append(": ").Append(global.Type.ToString())
        .Append(' ').Append(global.Mutability.ToString()).Append(' ').Append(global.Visibility.ToString()).Append(Flag(global.IsVolatile, "volatile"));
      if (global.Initializer is { } initializer) {
        this._text.Append(" = ");
        this.Expression(initializer);
      }

      this._text.Append('\n');
    }

    private void Foreign(IrForeignFunction function) {
      this.Line($"foreign {function.Name}({string.Join(", ", function.Parameters.Select(parameter => $"{parameter.Name}: {parameter.Type} {Marshal(parameter.Marshal)}"))}) -> {function.ReturnType} {Marshal(function.Result)}");
      this.Nested(() => this.Line($"library {Quoted(function.Library)}{Flag(function.IsPublic, "public")} {function.Origin} {function.Convention}"
        + $"{(function.EntryPoint is { } entry ? $" entry {Quoted(entry)}" : "")}{(function.CharSet is { } encoding ? $" charset {encoding}" : "")}"
        + $"{(function.SetLastError is { } keeps ? $" set-last-error {Truth(keeps)}" : "")}{(function.ExactSpelling is { } exact ? $" exact-spelling {Truth(exact)}" : "")}"));
    }

    private static string Marshal(IrMarshal marshal)
      => $"marshal[{marshal.Kind} {marshal.Direction} {marshal.Encoding} {marshal.BoolForm}{Flag(marshal.NativeSize, "native-size")}{Flag(marshal.Attributed, "attributed")}{Flag(marshal.Directed, "directed")}]";

    private void Function(string keyword, IrFunction function) {
      this.Line($"{keyword} {function.Name}({string.Join(", ", function.Parameters.Select(Declared))}) -> {function.ReturnType}{Flag(function.IsPublic, "public")}"
        + $"{(function.Absent != default ? $" absent {function.Absent}" : "")}{(function.OverloadOf is { } overloaded ? $" overload-of {overloaded}" : "")}"
        + $"{(function.SpecialisedFrom is { } specialised ? $" specialised-from {specialised}" : "")}");
      this.Nested(() => {
        if (function.Origin is { } origin)
          this.Origin(origin);

        foreach (var value in function.Defaults) {
          this.Start("default ");
          this.Expression(value);
          this._text.Append('\n');
        }

        foreach (var local in function.Locals)
          this.Line($"local {Declared(local)}");

        this.Statements(function.Body);
      });
    }

    private static string Declared(IrLocal local) => $"%{local.Name}: {local.Type}{(local.Mode != default ? $" {local.Mode}" : "")}";

    private void Statements(IrBlock block) {
      foreach (var statement in block.Statements)
        this.Statement(statement);
    }

    private void Block(IrBlock block) => this.Nested(() => this.Statements(block));

    private void Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          this.Line("block");
          this.Block(block);
          break;
        case IrAlternativeStmt alternative:
          this.Line("alternative");
          this.Block(alternative.Chosen);
          this.Line("original");
          this.Block(alternative.Original);
          break;
        case IrDeclare declaration:
          this.Start($"declare {Declared(declaration.Local)}");
          if (declaration.Initializer is { } initializer) {
            this._text.Append(" = ");
            this.Expression(initializer);
          }

          this._text.Append('\n');
          break;
        case IrAssign assignment:
          this.Assigned($"%{assignment.Local.Name} = ", assignment.Value);
          break;
        case IrGlobalAssign assignment:
          this.Assigned($"@{assignment.Global.Name} = ", assignment.Value);
          break;
        case IrStore store:
          this.Start("store ");
          this.Expression(store.Array);
          this._text.Append('[');
          this.Expression(store.Index);
          this._text.Append("] = ");
          this.Expression(store.Value);
          this._text.Append('\n');
          break;
        case IrFieldStore store:
          this.Start("store ");
          this.Expression(store.Target);
          this._text.Append('.').Append(store.Field.Name).Append(" = ");
          this.Expression(store.Value);
          this._text.Append('\n');
          break;
        case IrExprStmt expression:
          this.Assigned("eval ", expression.Expression);
          break;
        case IrWriteLine write:
          this.Assigned("writeline ", write.Value);
          break;
        case IrRefStore store:
          this.Assigned($"*%{store.Reference.Name} = ", store.Value);
          break;
        case IrIf conditional:
          this.Assigned("if ", conditional.Condition);
          this.Block(conditional.Then);
          if (conditional.Else is { } otherwise) {
            this.Line("else");
            this.Block(otherwise);
          }

          break;
        case IrWhile loop:
          this.Assigned("while ", loop.Condition);
          this.Block(loop.Body);
          break;
        case IrDoWhile loop:
          this.Line("do");
          this.Block(loop.Body);
          this.Assigned("while ", loop.Condition);
          break;
        case IrFor loop:
          this.Start("for ");
          this.Expression(loop.Condition);
          if (loop.PerIteration.Count > 0)
            this._text.Append(" per-iteration ").Append(string.Join(", ", loop.PerIteration.Select(local => "%" + local.Name)));

          this._text.Append('\n');
          this.Block(loop.Body);
          this.Line("step");
          this.Block(loop.Step);
          break;
        case IrSwitch choice:
          this.Assigned("switch ", choice.Value);
          this.Nested(() => {
            foreach (var section in choice.Sections) {
              this.Line($"case [{string.Join(", ", section.Labels.Select(Number))}]{Flag(section.IsDefault, "default")}");
              this.Block(section.Body);
            }
          });
          break;
        case IrBreak:
          this.Line("break");
          break;
        case IrContinue:
          this.Line("continue");
          break;
        case IrReturn { Value: { } value }:
          this.Assigned("return ", value);
          break;
        case IrReturn:
          this.Line("return");
          break;
        case IrThrow thrown:
          this.Assigned("throw ", thrown.Exception);
          break;
        case IrRethrow:
          this.Line("rethrow");
          break;
        case IrTry attempt:
          this.Line("try");
          this.Block(attempt.Body);
          foreach (var clause in attempt.Catches) {
            this.Start($"catch {clause.Class.Name}{(clause.Local is { } local ? $" {Declared(local)}" : "")}");
            if (clause.Filter is { } filter) {
              this._text.Append(" when ");
              this.Expression(filter);
            }

            this._text.Append('\n');
            this.Block(clause.Body);
          }

          if (attempt.Finally is { } final) {
            this.Line("finally");
            this.Block(final);
          }

          break;
        case IrUsing scope:
          this.Start($"using {Declared(scope.Resource)} dispose {scope.Dispose.Function}{Flag(scope.IsDeclaration, "declaration")} = ");
          this.Expression(scope.Initializer);
          this._text.Append('\n');
          this.Block(scope.Body);
          break;
        case IrMonitor monitor:
          this.Assigned("monitor ", monitor.Target);
          this.Block(monitor.Body);
          break;
        case IrForEachCollection loop:
          this.Start($"foreach {loop.Mode}{(loop.Element is { } element ? $" {Declared(element)}" : " _")}{(loop.Value is { } item ? $", {Declared(item)}" : "")} in ");
          this.Expression(loop.Collection);
          this._text.Append('\n');
          this.Block(loop.Body);
          break;
        case IrForEachSequence loop:
          this.Start($"foreach {Declared(loop.Element)} in sequence ");
          this.Expression(loop.Sequence);
          this._text.Append('\n');
          this.Block(loop.Body);
          break;
        case IrYield produced:
          this.Assigned("yield ", produced.Value);
          break;
        case IrYieldFrom delegated:
          this.Assigned("yield from ", delegated.Sequence);
          break;
        case IrYieldBreak:
          this.Line("yield break");
          break;
        default:
          throw IrTree.Unknown(statement);
      }
    }

    private void Assigned(string start, IrExpr value) {
      this.Start(start);
      this.Expression(value);
      this._text.Append('\n');
    }

    private void Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference:
          this._text.Append('%').Append(reference.Local.Name);
          break;
        case IrGlobalRef reference:
          this._text.Append('@').Append(reference.Global.Name);
          break;
        case IrConstRef reference:
          this._text.Append('#').Append(reference.Constant.Name);
          break;
        case IrConst constant:
          this.Node("Const", Value(constant.Type, constant.Value, true));
          break;
        case IrBigConst big:
          this.Node("BigConst", big.Value.ToString(CultureInfo.InvariantCulture));
          break;
        case IrStrConst text:
          this.Node("Str", Quoted(text.Value));
          break;
        case IrUnary unary:
          this.Node("Unary", unary.Op.ToString(), unary.Operand);
          break;
        case IrBinary binary:
          this.Node($"Binary", $"{binary.Op} {binary.Type}", binary.Left, binary.Right);
          break;
        case IrConvert conversion:
          this.Node("Convert", $"{conversion.Type} {conversion.Contract}", conversion.Operand);
          break;
        case IrConditional choice:
          this.Node("Conditional", null, choice.Condition, choice.WhenTrue, choice.WhenFalse);
          break;
        case IrArrayLoad load:
          this.Node("ArrayLoad", null, load.Array, load.Index);
          break;
        case IrArrayLength length:
          this.Node("ArrayLength", null, length.Array);
          break;
        case IrNewArray creation:
          this.Node("NewArray", creation.Type.ToString(), creation.Length);
          break;
        case IrCall call:
          this.Node("Call", $"{call.Function} {call.Type}", [.. call.Arguments]);
          break;
        case IrStep step:
          this.Node("Step", $"{(step.Increment ? "increment" : "decrement")} {(step.Postfix ? "postfix" : "prefix")}{Flag(step.Trap, "trap")}", step.Target);
          break;
        case IrStructNew creation:
          this.Node("StructNew", creation.Type.ToString(), [.. creation.Arguments]);
          break;
        case IrStructDefault value:
          this.Node("StructDefault", value.Type.ToString());
          break;
        case IrFieldLoad load:
          this.Node("FieldLoad", load.Field.Name, load.Target);
          break;
        case IrStructEquals equality:
          this.Node("StructEquals", null, equality.Left, equality.Right);
          break;
        case IrIntrinsic intrinsic:
          this.Node("Intrinsic", $"{intrinsic.Op} {intrinsic.Type}", [.. intrinsic.Arguments]);
          break;
        case IrNew creation:
          this.Node("New", $"{creation.Type} {creation.Constructor.Function}", [.. creation.Arguments]);
          break;
        case IrNull value:
          this.Node("Null", value.Type.ToString());
          break;
        case IrMethodCall call:
          this.Node("MethodCall", $"{call.Method.Function} {call.Type} {call.Kind}{(call.Target is null ? " static" : "")}", [.. call.Target is { } target ? [target] : (IrExpr[])[], .. call.Arguments]);
          break;
        case IrReferenceEquals equality:
          this.Node("ReferenceEquals", null, equality.Left, equality.Right);
          break;
        case IrTypeTest test:
          this.Node("TypeTest", test.Target.ToString(), test.Value);
          break;
        case IrCast cast:
          this.Node("Cast", cast.Type.ToString(), cast.Value);
          break;
        case IrAsCast cast:
          this.Node("AsCast", cast.Type.ToString(), cast.Value);
          break;
        case IrGenericEquals equality:
          this.Node("GenericEquals", null, equality.Left, equality.Right);
          break;
        case IrGenericCompare order:
          this.Node("GenericCompare", null, order.Left, order.Right);
          break;
        case IrNone none:
          this.Node("None", $"{none.Type} {none.Missing}");
          break;
        case IrSome some:
          this.Node("Some", $"{some.Type} {some.Missing}", some.Value);
          break;
        case IrIsNone test:
          this.Node("IsNone", test.Missing.ToString(), test.Value);
          break;
        case IrUnwrap unwrap:
          this.Node("Unwrap", unwrap.IsTested ? "tested" : null, unwrap.Value);
          break;
        case IrCoalesce coalesce:
          this.Node("Coalesce", null, coalesce.Value, coalesce.Fallback);
          break;
        case IrIsNull test:
          this.Node("IsNull", null, test.Value);
          break;
        case IrBind bind:
          this.Node("Bind", Declared(bind.Local), bind.Value);
          break;
        case IrThrowExpression thrown:
          this.Node("ThrowExpression", thrown.Type.ToString(), thrown.Exception);
          break;
        case IrCollection operation:
          this.Node("Collection", $"{operation.Op} {operation.Type}", [.. operation.Arguments]);
          break;
        case IrLambda lambda:
          this._text.Append("Lambda[").Append(lambda.Type.ToString())
            .Append(" captures(").Append(string.Join(", ", lambda.Captures.Select(Declared))).Append(')')
            .Append(" parameters(").Append(string.Join(", ", lambda.Parameters.Select(Declared))).Append(')')
            .Append(" locals(").Append(string.Join(", ", lambda.Locals.Select(Declared))).Append(")] {\n");
          this.Block(lambda.Body);
          this._text.Append(' ', this._indent).Append('}');
          break;
        case IrFunctionRef reference:
          this.Node("FunctionRef", $"{reference.Function} {reference.Type}");
          break;
        case IrBoundMethod bound:
          this.Node("BoundMethod", $"{bound.Method.Function} {bound.Type} {bound.Kind}{(bound.Receiver is null ? " static" : "")}", [.. bound.Receiver is { } receiver ? [receiver] : (IrExpr[])[]]);
          break;
        case IrInvoke invocation:
          this.Node("Invoke", invocation.Type.ToString(), [invocation.Callee, .. invocation.Arguments]);
          break;
        case IrArraySequence sequence:
          this.Node("ArraySequence", sequence.Type.ToString(), sequence.Array);
          break;
        case IrSequence operation:
          this.Node("Sequence", $"{operation.Op} {operation.Type}", [.. operation.Arguments]);
          break;
        case IrCursor operation:
          this.Node("Cursor", $"{operation.Op} {operation.Type}", [.. operation.Arguments]);
          break;
        case IrAwait awaited:
          this.Node("Await", awaited.Type.ToString(), awaited.Operand);
          break;
        case IrAsync operation:
          this.Node("Async", $"{operation.Op} {operation.Type}", [.. operation.Arguments]);
          break;
        case IrHost operation:
          this.Node("Host", $"{operation.Op} {operation.Type}{(operation.File is { } file ? $" file {file.Mode}{(file.Binary ? " binary" : "")}{(file.Encoding is { } encoding ? $" {encoding}" : "")}{(file.Newline is { } newline ? $" {newline}" : "")}" : "")}",
            [.. operation.Arguments]);
          break;
        case IrForeignCall call:
          this.Node("ForeignCall", $"{call.Function} {call.Type}", [.. call.Arguments]);
          break;
        case IrLastError error:
          this.Node("LastError", error.PInvoke ? "pinvoke" : "native");
          break;
        case IrVariantOf made:
          this.Node("VariantOf", made.Tag.ToString(), [.. made.Value is { } carried ? [carried] : (IrExpr[])[]]);
          break;
        case IrVariantTagOf tag:
          this.Node("VariantTagOf", null, tag.Value);
          break;
        case IrVariantValue value:
          this.Node("VariantValue", $"{value.Tag} {value.Type}{Flag(value.IsTested, "tested")}", value.Value);
          break;
        case IrUnionOf made:
          this.Node("UnionOf", $"{made.Type} {Number(made.Member)}", made.Value);
          break;
        case IrUnionTagOf tag:
          this.Node("UnionTagOf", null, tag.Value);
          break;
        case IrUnionValue value:
          this.Node("UnionValue", $"{Number(value.Member)} {value.Type}{Flag(value.IsTested, "tested")}", value.Value);
          break;
        case IrBlockValue block:
          this._text.Append("BlockValue {\n");
          this.Block(block.Body);
          this._text.Append(' ', this._indent).Append("} (");
          this.Expression(block.Value);
          this._text.Append(')');
          break;
        case IrRef reference:
          this.Node("Ref", null, reference.Place);
          break;
        case IrRefLoad load:
          this._text.Append("*%").Append(load.Reference.Name);
          break;
        case IrAlternative alternative:
          this.Node("Alternative", null, alternative.Chosen, alternative.Original);
          break;
        default:
          throw IrTree.Unknown(expression);
      }
    }

    private void Node(string kind, string? attributes, params IrExpr[] operands) {
      this._text.Append(kind);
      if (attributes is not null)
        this._text.Append('[').Append(attributes).Append(']');

      // A leaf has its attributes alone: Const[i32 5].
      if (operands.Length == 0 && attributes is not null)
        return;

      this._text.Append('(');
      for (var index = 0; index < operands.Length; ++index) {
        if (index > 0)
          this._text.Append(", ");

        this.Expression(operands[index]);
      }

      this._text.Append(')');
    }

    private void Nested(Action body) {
      this._indent += 2;
      body();
      this._indent -= 2;
    }

    private void Start(string text) => this._text.Append(' ', this._indent).Append(text);

    private void Line(string text) => this._text.Append(' ', this._indent).Append(text).Append('\n');

    private void Blank() => this._text.Append('\n');

  }

  /// <summary>
  /// A value as a constant of the type carries it: a truth value as <c>true</c> or <c>false</c>, an integer in
  /// decimal (a <c>u64</c> unsigned), a floating-point number as its shortest round-trip text and its bits.
  /// </summary>
  private static string Value(IrType type, long value, bool typed = false) {
    var representation = type.Representation;
    var text = representation == IrType.Bool ? Truth(value != 0)
      : representation == IrType.F64 ? $"{Number(BitConverter.Int64BitsToDouble(value))} 0x{value:X16}"
      : representation == IrType.F32 ? $"{Number(BitConverter.Int32BitsToSingle((int)value))} 0x{(uint)value:X8}"
      : representation == IrType.U64 ? unchecked((ulong)value).ToString(CultureInfo.InvariantCulture)
      : Number(value);
    return typed ? $"{type} {text}" : text;
  }

  private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

  private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

  // "R" keeps -0 as -0 and names NaN and the infinities; the bits beside it tell the NaNs apart.
  private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);

  private static string Truth(bool value) => value ? "true" : "false";

  private static string Flag(bool value, string name) => value ? " " + name : "";

  private static string Listed(IEnumerable<IrType> types) => string.Join(", ", types);

  /// <summary>A text in double quotes, a quote, a backslash and every code unit outside printable ASCII escaped, an unpaired surrogate kept as its unit.</summary>
  private static string Quoted(string text) {
    var quoted = new StringBuilder(text.Length + 2).Append('"');
    foreach (var unit in text)
      quoted.Append(unit switch {
        '"' => "\\\"",
        '\\' => "\\\\",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        < ' ' or > '~' => $"\\u{(int)unit:X4}",
        _ => unit.ToString()
      });

    return quoted.Append('"').ToString();
  }

}
