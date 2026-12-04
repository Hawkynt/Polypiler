"""Runs calls of print.py in CPython and prints what each one did and wrote: the oracle of print (#1843).

Standard input is the request of tests/fixtures/prototype/python/oracle.py: "module" and "calls", every
argument {"int": "<digits>"}. One line is printed per call: "None" or "raise <exception class>", then
", wrote " and the repr of what the call wrote to standard output.
"""

import contextlib
import importlib.util
import io
import json
import sys


def main():
    request = json.loads(sys.stdin.read())
    spec = importlib.util.spec_from_file_location("fixture", request["module"])
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    for name, arguments in request["calls"]:
        written = io.StringIO()
        try:
            with contextlib.redirect_stdout(written):
                result = getattr(module, name)(*[int(argument["int"]) for argument in arguments])
            line = repr(result)
        except Exception as error:
            line = "raise " + type(error).__name__
        sys.stdout.write(line + ", wrote " + repr(written.getvalue()) + "\n")


if __name__ == "__main__":
    main()
