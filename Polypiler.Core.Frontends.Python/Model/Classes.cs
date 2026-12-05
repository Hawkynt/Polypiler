using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>
/// The built-in exceptions of Python the import knows, as classes of the IR (docs/reference/exceptions.md,
/// "Python"): each one the IR's library has stands for itself - <c>ValueError</c> is
/// <c>ArgumentException</c>, <c>ArithmeticError</c> is <c>ArithmeticException</c>, the base of
/// <c>ZeroDivisionError</c> and <c>OverflowError</c> as in Python - and the few the library has not,
/// such as <c>LookupError</c> and <c>NotImplementedError</c>, are declared by the module beside it,
/// derived from the library class Python derives them from. A handler of <c>LookupError</c> also
/// catches the library's <c>IndexOutOfRangeException</c> and <c>KeyNotFoundException</c>.
/// <para>An import runs on one thread; the registry of the import running is <see cref="Current"/>.</para>
/// </summary>
internal sealed class Classes {

  [System.ThreadStatic]
  private static Classes? _current;

  /// <summary>The library class every built-in exception the library has stands for.</summary>
  private static readonly Dictionary<string, IrClassType> _library = new() {
    ["BaseException"] = IrExceptionClass.Exception,
    ["Exception"] = IrExceptionClass.Exception,
    ["ArithmeticError"] = IrExceptionClass.ArithmeticException,
    ["ZeroDivisionError"] = IrExceptionClass.DivideByZeroException,
    ["OverflowError"] = IrExceptionClass.OverflowException,
    ["ValueError"] = IrExceptionClass.ArgumentException,
    ["TypeError"] = IrExceptionClass.InvalidCastException,
    ["IndexError"] = IrExceptionClass.IndexOutOfRangeException,
    ["KeyError"] = IrExceptionClass.KeyNotFoundException,
    ["AssertionError"] = IrExceptionClass.AssertionException,
    ["RuntimeError"] = IrExceptionClass.InvalidOperationException,
    // The OS exceptions (#1761) are the IR's error of the host; each subclass is the error of one kind.
    ["OSError"] = IrExceptionClass.IoError,
    ["FileNotFoundError"] = IrExceptionClass.IoError,
    ["PermissionError"] = IrExceptionClass.IoError,
    ["FileExistsError"] = IrExceptionClass.IoError,
    ["IsADirectoryError"] = IrExceptionClass.IoError,
    ["NotADirectoryError"] = IrExceptionClass.IoError,
    ["UnicodeDecodeError"] = IrExceptionClass.IoError
  };

  /// <summary>The names Python keeps for <c>OSError</c>.</summary>
  private static readonly HashSet<string> _aliases = ["IOError", "EnvironmentError"];

  /// <summary>The built-in exceptions the module declares, with the built-in each derives from.</summary>
  private static readonly Dictionary<string, string> _declared = new() {
    ["LookupError"] = "Exception",
    ["NotImplementedError"] = "RuntimeError",
    ["UnicodeEncodeError"] = "ValueError",
    ["AttributeError"] = "Exception",
    ["error"] = "Exception"
  };

  private readonly Dictionary<string, ClassModel> _made = [];

  /// <summary>The registry of the import running on this thread.</summary>
  public static Classes Current {
    get => _current ??= new();
    set => _current = value;
  }

  /// <summary>The classes the module declares for built-in exceptions the library has not, in the order they were first used.</summary>
  public IEnumerable<ClassModel> Declared => this._made.Values.Where(type => _declared.ContainsKey(type.Name));

  /// <summary>The name of the built-in exception of Python an IR class stands for: the first of the library's, or the class's own name.</summary>
  public static string PythonName(IrClassType type) => _library.FirstOrDefault(pair => pair.Value == type).Key ?? (type.Name == "StructError" ? "struct.error" : type.Name);

  /// <summary>Whether a name is a built-in exception of the import.</summary>
  public static bool IsBuiltinException(string name) => _library.ContainsKey(name) || _aliases.Contains(name) || (_declared.ContainsKey(name) && name != "error");

  /// <summary>A class of the module or a built-in exception by its name, or <see langword="null"/>.</summary>
  public static ClassModel? Of(ModuleModel module, string name)
    => module.Classes.TryGetValue(name, out var type) ? type : IsBuiltinException(name) ? Builtin(name) : null;

  /// <summary>The class of a built-in exception; <c>error</c> is <c>struct.error</c>.</summary>
  public static ClassModel Builtin(string name) => Current.Make(name);

  private ClassModel Make(string name) {
    if (_aliases.Contains(name))
      return this.Make("OSError");

    if (this._made.TryGetValue(name, out var made))
      return made;

    if (_library.TryGetValue(name, out var library)) {
      made = new ClassModel(name, ClassKind.BuiltinException, null) { Base = Parent(name) is { } parent ? this.Make(parent) : null };
      made.Ir = library;
    } else {
      made = new ClassModel(name, ClassKind.BuiltinException, null) { Base = this.Make(_declared[name]) };
    }

    this._made[name] = made;
    return made;
  }

  /// <summary>The built-in the IR's library class of a built-in derives from, as Python derives it.</summary>
  private static string? Parent(string name) => name switch {
    "ZeroDivisionError" or "OverflowError" => "ArithmeticError",
    "BaseException" or "Exception" => null,
    _ when PyOsErrors.Subclasses.ContainsKey(name) => "OSError",
    // UnicodeDecodeError is a ValueError in Python: a handler of ValueError also catches the IR's error of invalid data (#1854).
    "UnicodeDecodeError" => "ValueError",
    _ => "Exception"
  };

  /// <summary>
  /// The IR classes a handler of a class catches: the class itself, and for <c>LookupError</c> the
  /// library classes of <c>IndexError</c> and <c>KeyError</c>, which do not derive from it.
  /// </summary>
  public static IReadOnlyList<IrClassType> Caught(ClassModel type)
    => type.Name == "LookupError" && type.Kind == ClassKind.BuiltinException
      ? [type.Ir!, IrExceptionClass.IndexOutOfRangeException, IrExceptionClass.KeyNotFoundException]
      : [type.Ir!];

  /// <summary>Whether a class is the built-in <c>ValueError</c>, whose handler also catches <c>UnicodeDecodeError</c>.</summary>
  public static bool IsValueError(ClassModel type) => type.Kind == ClassKind.BuiltinException && type.Name == "ValueError";

  /// <summary>
  /// The IR classes a handler of a class catches, each with the kind of the IR's error of the host it
  /// selects (#1761): those of <see cref="Caught"/>, and for <c>ValueError</c> in an import that decodes
  /// also that error of invalid data, which is <c>UnicodeDecodeError</c> (#1854).
  /// </summary>
  public static IEnumerable<(IrClassType Class, (IrIoErrorKind Kind, bool Equal)? Selects)> Handled(ClassModel type, bool decodes) {
    var caught = Caught(type).Select(caught => (caught, Selects(type)));
    return decodes && IsValueError(type) ? caught.Append((IrExceptionClass.IoError, (IrIoErrorKind.InvalidData, true))) : caught;
  }

  /// <summary>
  /// The kind of the IR's error of the host a handler of a built-in selects (#1761): a subclass of
  /// <c>OSError</c> its own kind, <c>UnicodeDecodeError</c> invalid data, and <c>OSError</c> every kind
  /// but invalid data, which is no <c>OSError</c> in Python; <see langword="null"/> for every other class.
  /// </summary>
  public static (IrIoErrorKind Kind, bool Equal)? Selects(ClassModel type) {
    if (type.Kind != ClassKind.BuiltinException || type.Ir != IrExceptionClass.IoError)
      return null;

    return PyOsErrors.Subclasses.TryGetValue(type.Name, out var kind) ? (kind, true)
      : type.Name == "UnicodeDecodeError" ? (IrIoErrorKind.InvalidData, true) : (IrIoErrorKind.InvalidData, false);
  }

}
