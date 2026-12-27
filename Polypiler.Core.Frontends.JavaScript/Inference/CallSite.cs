using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// A call a copy of a function is chosen for (#2647): the callee of the call, and the function that makes it where a copy of that
/// function calls another copy than the function itself (#2839). The copies of a function share its nodes, so the node alone names
/// the call in every one of them.
/// </summary>
/// <param name="Callee">The callee of the call.</param>
/// <param name="Caller">The name of the function that makes the call, or null for the call in every function that has it.</param>
internal readonly record struct CallSite(Node Callee, string? Caller = null);
