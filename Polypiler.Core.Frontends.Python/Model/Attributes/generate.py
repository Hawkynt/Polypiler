"""Writes attributes.txt: which attributes the modules of the standard library the frontend imports
have in CPython 3.14 on linux, win32 and darwin (#2052).

usage: python3.14 -I generate.py <typeshed>/stdlib > attributes.txt

typeshed's stubs (Apache-2.0, see THIRD-PARTY-NOTICE.typeshed.txt) state by their sys.platform and
sys.version_info conditions which platform has which name. The CPython 3.14 that runs this script is
the oracle for linux: where its dir() and the stubs disagree - an attribute of some builds only, such
as sys.gettotalrefcount - and for a name only dir() lists, the other platforms are not known and the
line says '?'. A name only the interactive interpreter sets, such as sys.last_exc, is on no platform: a
translated program runs as a script. A name on no line is on no platform.
"""
import ast, importlib, os, sys

MODULES = ["math", "os", "os.path", "struct", "sys"]
PLATFORMS = {"l": "linux", "w": "win32", "d": "darwin"}
# Every module has these, whatever its platform.
COMMON = {"__name__", "__doc__", "__package__", "__loader__", "__spec__"}
# Only the interactive interpreter sets these; a translated program is a script, which has none of them.
INTERACTIVE = {("sys", "last_exc"), ("sys", "last_type"), ("sys", "last_value"), ("sys", "last_traceback"), ("sys", "ps1"), ("sys", "ps2")}
root = sys.argv[1]


def stub(module):
    path = os.path.join(root, *module.split("."))
    path = path + ".pyi" if os.path.exists(path + ".pyi") else os.path.join(path, "__init__.pyi")
    return ast.parse(open(path, encoding="utf-8").read())


def truth(test, platform):
    """The value of a condition of a stub on a platform and 3.14; None where it tests anything else."""
    if isinstance(test, ast.BoolOp):
        values = [truth(value, platform) for value in test.values]
        if None in values:
            return None
        return all(values) if isinstance(test.op, ast.And) else any(values)
    if isinstance(test, ast.UnaryOp) and isinstance(test.op, ast.Not):
        value = truth(test.operand, platform)
        return None if value is None else not value
    if isinstance(test, ast.Compare) and len(test.ops) == 1:
        subject = {"sys.platform": platform, "sys.version_info": (3, 14)}.get(ast.unparse(test.left))
        if subject is None:
            return None
        other = ast.literal_eval(test.comparators[0])
        return {ast.Eq: subject == other, ast.NotEq: subject != other, ast.GtE: subject >= other, ast.Lt: subject < other,
                ast.Gt: subject > other, ast.LtE: subject <= other, ast.In: subject in other, ast.NotIn: subject not in other}[type(test.ops[0])]
    if isinstance(test, ast.Call) and ast.unparse(test.func) == "sys.platform.startswith":
        return platform.startswith(ast.literal_eval(test.args[0]))
    return None


def names(body, platform, found):
    for node in body:
        if isinstance(node, ast.If):
            taken = truth(node.test, platform)
            names(node.body + node.orelse if taken is None else node.body if taken else node.orelse, platform, found)
        elif isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
            found.add(node.name)
        elif isinstance(node, ast.AnnAssign) and isinstance(node.target, ast.Name):
            found.add(node.target.id)
        elif isinstance(node, ast.Assign):
            found.update(target.id for target in node.targets if isinstance(target, ast.Name))
        elif isinstance(node, (ast.Import, ast.ImportFrom)):
            for alias in node.names:
                if alias.name == "*" and isinstance(node, ast.ImportFrom) and node.level == 0:
                    names(stub(node.module).body, platform, found)
                elif alias.asname is not None and alias.asname == alias.name:
                    found.add(alias.name)


print(f"# Attributes of modules of the standard library in CPython {sys.version_info.major}.{sys.version_info.minor} (oracle for linux: {sys.version.split()[0]}),")
print("# from typeshed's stubs; written by generate.py. A line is: module name platforms, platforms of l (linux),")
print("# w (win32), d (darwin), or ? where they are not known. A name on no line is on no platform.")
for module in MODULES:
    tree = stub(module)
    per = {key: set() for key in PLATFORMS}
    for key, platform in PLATFORMS.items():
        names(tree.body, platform, per[key])
    live = set(dir(importlib.import_module(module)))
    for name in sorted(set().union(*per.values()) | live):
        if name in COMMON and name in live:
            platforms = "lwd"
        elif (module, name) in INTERACTIVE:
            platforms = ""
        elif name in live and (name not in per["l"]):
            platforms = "?"
        elif name not in live and name in per["l"]:
            platforms = "?"
        else:
            platforms = "".join(key for key in PLATFORMS if name in per[key])
        if platforms:
            print(module, name, platforms)
