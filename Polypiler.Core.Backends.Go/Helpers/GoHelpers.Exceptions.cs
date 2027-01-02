using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of exceptions (#3032). Go's <c>recover</c> stops a panic only in a function a <c>defer</c>
/// runs and gives whatever the panic was given: the text of the generated code's own, a <c>runtime.Error</c>
/// of Go's; and <c>panic</c> takes <c>nil</c>, where the IR traps.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the helper that runs a function and gives the panic that ended it as an <c>error</c>.</summary>
  public const string Try = "plyTry";

  /// <summary>The name of the helper that gives an <c>error</c> back that is none, and panics for <c>nil</c>.</summary>
  public const string NotNilError = "plyNotNilError";

  /// <summary>The name of <see cref="Try"/> in a module that asks for a class of the library (#3212): a panic with a text is a <see cref="Trap"/>.</summary>
  public const string Catch = "plyCatch";

  /// <summary>The name of the error type of a panic whose text tells which trap of the IR it is.</summary>
  public const string Trap = "plyTrap";

  /// <summary>The name of the helper that tells whether an error is a trap whose text begins with one of those given.</summary>
  public const string IsTrap = "plyIsTrap";

  /// <summary>The name of the error of the library's that has an inner exception (#4657).</summary>
  public const string CausedError = "plyCausedError";

  /// <summary>The name of the helper that gives the address of an element of a list and panics outside it, in a module that tells an index outside a list from one outside an array (#4753).</summary>
  public const string At = "plyAt";

  /// <summary>The next index of a loop over a list, or the panic where its body changed the list (#4956).</summary>
  public const string NextIndex = "plyNextIndex";

  /// <summary>The name of the helper that gives a word of a list of bytes as <see cref="At"/> gives an element.</summary>
  public const string Part = "plyPart";

  /// <summary>The error types of the classes of the library, by their names.</summary>
  private static readonly HashSet<string> _errorTypes = [.. IrExceptionClass.All.Select(ErrorType), Trap];

  /// <summary>The name of the error type of a class of the library: its message as a string.</summary>
  public static string ErrorType(IrClassType type) => "ply" + type.Name;

  /// <summary>The text of a helper of exceptions, or <see langword="null"/> for another name.</summary>
  private static string? ExceptionText(string name) => name switch {
    Try => """
      func plyTry(body func()) (err error) {
      	defer func() {
      		if v := recover(); v != nil {
      			e, ok := v.(error)
      			if !ok {
      				e = errors.New(fmt.Sprint(v))
      			}
      			err = e
      		}
      	}()
      	body()
      	return nil
      }
      """,
    Catch => """
      func plyCatch(body func()) (err error) {
      	defer func() {
      		if v := recover(); v != nil {
      			e, ok := v.(error)
      			if !ok {
      				e = plyTrap(fmt.Sprint(v))
      			}
      			err = e
      		}
      	}()
      	body()
      	return nil
      }
      """,
    At => $$"""
      func plyAt[T any](list *[]T, index int) *T {
      	if uint(index) >= uint(len(*list)) {
      		panic("{{ArgumentOutOfRange}}")
      	}
      	return &(*list)[index]
      }
      """,
    NextIndex => $$"""
      func plyNextIndex(index int, changed bool) int {
      	if changed {
      		panic("{{CollectionModified}}")
      	}
      	return index + 1
      }
      """,
    Part => $$"""
      func plyPart[T any](list *[]T, index, count int) []T {
      	if index < 0 || index > len(*list)-count {
      		panic("{{ArgumentOutOfRange}}")
      	}
      	return (*list)[index:]
      }
      """,
    IsTrap => """
      func plyIsTrap(err error, texts []string) bool {
      	switch err.(type) {
      	case plyTrap, runtime.Error:
      		text := strings.TrimPrefix(err.Error(), "runtime error: ")
      		for _, t := range texts {
      			if strings.HasPrefix(text, t) {
      				return true
      			}
      		}
      	}
      	return false
      }
      """,
    _ when _errorTypes.Contains(name) => $"type {name} string\n\nfunc (e {name}) Error() string {{\n\treturn string(e)\n}}",
    CausedError => """
      // plyCausedError is an error that was made because of another.
      type plyCausedError struct {
      	error
      	inner error
      }

      func (e *plyCausedError) Unwrap() error {
      	return e.inner
      }
      """,
    NotNilError => Body(name, "e error", "error", ["if e == nil {", "\tpanic(\"null reference\")", "}", "return e"]),
    _ => null
  };

}
