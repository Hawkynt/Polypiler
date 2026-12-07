"""Records what CPython does with each step of files.json (#1760) into golden/files.golden.json.

Run it with CPython 3.14 as `python3 -I -B record_files.py` from any directory. Every scenario runs in a
fresh temporary directory twice: once on a host whose line separator is "\\n" (linux) and once on one
whose separator is "\\r\\n" (windows), where a universal newline handling writes newline='\\r\\n', as
CPython on Windows writes newline=None. A step's result is its value - the text read, the bytes read in
hex, whether a path exists, the names of a directory, the size of a file - or the error it raised: the
kind of the IR's IoError, with the path, or "closed" (ValueError) and "unsupported"
(io.UnsupportedOperation). At the end the bytes of every file of the directory are recorded in hex.

The steps on directories (#1942) are os.mkdir, os.rmdir, os.listdir and os.path.getsize. Where the
IR's statement of them is narrower than CPython, the step says so before it calls: listdir gives the
names in ordinal order, and size of a directory raises IsADirectoryError, as getsize does not. A
directory removed that is not empty raises OSError with ENOTEMPTY, the IR's DirectoryNotEmpty.
"""

import errno
import io
import json
import os
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))

NEWLINES = {"universal": None, "untranslated": "", "lf": "\n", "crlf": "\r\n", "cr": "\r"}

KINDS = [
    (FileNotFoundError, "NotFound"),
    (PermissionError, "PermissionDenied"),
    (FileExistsError, "AlreadyExists"),
    (IsADirectoryError, "IsADirectory"),
    (NotADirectoryError, "NotADirectory"),
]


def error(exception):
    if isinstance(exception, io.UnsupportedOperation):
        return {"error": "unsupported"}
    if isinstance(exception, UnicodeError):
        return {"error": "InvalidData"}
    if isinstance(exception, OSError):
        kind = next((name for type_, name in KINDS if isinstance(exception, type_)), "Other")
        if kind == "Other" and exception.errno == errno.ENOTEMPTY:
            kind = "DirectoryNotEmpty"
        return {"error": kind, "path": exception.filename}
    if isinstance(exception, ValueError):
        return {"error": "closed"}
    raise exception


def run(scenario, host):
    files = {}
    results = []
    for step in scenario["steps"]:
        op = step["op"]
        try:
            if op == "open":
                binary = step.get("binary", False)
                mode = step["mode"] + ("b" if binary else "")
                if binary:
                    files[step["file"]] = open(step["path"], mode)
                else:
                    newline = NEWLINES[step["newline"]]
                    if newline is None and host == "windows" and step["mode"] != "r":
                        newline = "\r\n"
                    files[step["file"]] = open(step["path"], mode, encoding=step["encoding"], newline=newline)
                value = None
            elif op == "read":
                value = files[step["file"]].read()
            elif op == "readline":
                value = files[step["file"]].readline()
            elif op == "write":
                if "bytes" in step:
                    data = bytes.fromhex(step["bytes"])
                elif "units" in step:
                    units = bytes.fromhex(step["units"])
                    data = "".join(chr(units[i] << 8 | units[i + 1]) for i in range(0, len(units), 2))
                else:
                    data = step["text"]
                files[step["file"]].write(data)
                files[step["file"]].flush()
                value = None
            elif op == "close":
                files[step["file"]].close()
                value = None
            elif op == "exists":
                value = os.path.exists(step["path"])
            elif op == "remove":
                os.remove(step["path"])
                value = None
            elif op == "mkdir":
                os.mkdir(step["path"])
                value = None
            elif op == "rmdir":
                os.rmdir(step["path"])
                value = None
            elif op == "listdir":
                value = {"names": sorted(os.listdir(step["path"]))}
            elif op == "size":
                if os.path.isdir(step["path"]):
                    raise IsADirectoryError(errno.EISDIR, os.strerror(errno.EISDIR), step["path"])
                value = {"size": os.path.getsize(step["path"])}
            else:
                raise ValueError("no step " + op)
            if isinstance(value, bytes):
                value = {"bytes": value.hex()}
            results.append({"value": value})
        except Exception as exception:  # noqa: BLE001 - every error a step raises is its result
            results.append(error(exception))
    for file in files.values():
        try:
            file.close()
        except Exception:  # noqa: BLE001 - a file whose last write failed may fail to close
            pass
    contents = {}
    for name in sorted(os.listdir(".")):
        if os.path.isfile(name):
            with open(name, "rb") as stream:
                contents[name] = stream.read().hex()
    return {"steps": results, "files": contents}


def main():
    with open(os.path.join(HERE, "files.json"), encoding="utf-8") as stream:
        scenarios = json.load(stream)["scenarios"]
    golden = {"python": sys.version.split()[0], "hosts": {}}
    origin = os.getcwd()
    for host in ("linux", "windows"):
        golden["hosts"][host] = {}
        for scenario in scenarios:
            with tempfile.TemporaryDirectory(dir=os.environ.get("TMPDIR")) as work:
                os.chdir(work)
                try:
                    golden["hosts"][host][scenario["name"]] = run(scenario, host)
                finally:
                    os.chdir(origin)
    os.makedirs(os.path.join(HERE, "golden"), exist_ok=True)
    with open(os.path.join(HERE, "golden", "files.golden.json"), "w", encoding="utf-8", newline="\n") as stream:
        json.dump(golden, stream, indent=1, ensure_ascii=True)
        stream.write("\n")


if __name__ == "__main__":
    main()
