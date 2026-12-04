"""Files of the host (#1761): open(), the file objects and the OS exceptions, each function called on every int from -3 to 12.

Every call runs in a fresh directory, and every function removes the files it makes, so no call sees
the files of another. The text is shown with its carriage returns as R and its line feeds as N, so a
newline handling shows in what a function returns.
"""

import os


def shown(text: str) -> str:
    return text.replace("\r", "R").replace("\n", "N")


def write_read(n: int) -> str:
    with open("t.txt", "w", encoding="utf-8") as out:
        written = out.write("hé" * n + "\n")
    with open("t.txt", encoding="utf-8") as inp:
        text = inp.read()
    os.remove("t.txt")
    return str(written) + " " + shown(text)


def append_lines(n: int) -> str:
    with open("a.txt", "w") as out:
        out.write("first\n")
    for i in range(n):
        with open("a.txt", "a") as more:
            more.write("line " + str(i) + "\n")
    lines = []
    with open("a.txt") as inp:
        for line in inp:
            lines.append(shown(line))
    os.remove("a.txt")
    return "|".join(lines)


def read_lines(n: int) -> str:
    f = open("r.txt", "w", encoding="utf-8")
    f.write("x\n" * n + "last")
    f.close()
    f = open("r.txt", encoding="utf-8")
    first = f.readline()
    rest = f.readlines()
    after = f.readline()
    f.close()
    closed = f.closed
    os.remove("r.txt")
    return shown(first) + " " + str(len(rest)) + " " + shown(after) + " " + str(closed)


def written_newline(n: int) -> str:
    text = "a\nb\r\nc\r" + "d" * n
    k = n % 4
    if k == 0:
        f = open("n.txt", "w", newline="")
    elif k == 1:
        f = open("n.txt", "w", newline="\n")
    elif k == 2:
        f = open("n.txt", "w", newline="\r\n")
    else:
        f = open("n.txt", "w", newline="\r")
    f.write(text)
    f.close()
    with open("n.txt", newline="") as raw:
        result = shown(raw.read())
    os.remove("n.txt")
    return result


def read_newline(n: int) -> str:
    with open("m.txt", "w", newline="") as out:
        out.write("a\nb\r\nc\rd" * (n % 3 + 1))
    k = n % 5
    if k == 0:
        f = open("m.txt")
    elif k == 1:
        f = open("m.txt", newline=None)
    elif k == 2:
        f = open("m.txt", newline="\n")
    elif k == 3:
        f = open("m.txt", newline="\r\n")
    else:
        f = open("m.txt", newline="\r")
    lines = []
    line = f.readline()
    while line != "":
        lines.append(shown(line))
        line = f.readline()
    f.close()
    os.remove("m.txt")
    return "|".join(lines)


def universal(n: int) -> str:
    with open("u.txt", "w") as out:
        out.write("a\n" * n)
    with open("u.txt") as inp:
        text = inp.read()
    os.remove("u.txt")
    return shown(text)


def encodings(n: int) -> str:
    text = "hé" + "!" * n
    k = n % 4
    if k == 0:
        out = open("e.txt", "w", encoding="utf-8")
    elif k == 1:
        out = open("e.txt", "w", encoding="utf-8-sig")
    elif k == 2:
        out = open("e.txt", "w", encoding="latin-1")
    else:
        out = open("e.txt", "w", encoding="utf-16")
    out.write(text)
    out.close()
    with open("e.txt", "rb") as raw:
        size = len(raw.read())
    if k == 0:
        inp = open("e.txt", encoding="utf-8")
    elif k == 1:
        inp = open("e.txt", encoding="utf-8-sig")
    elif k == 2:
        inp = open("e.txt", encoding="latin-1")
    else:
        inp = open("e.txt", encoding="utf-16")
    back = inp.read()
    inp.close()
    os.remove("e.txt")
    return str(size) + " " + str(back == text)


def binary(n: int) -> str:
    with open("b.bin", "wb") as out:
        out.write(b"\x00\xff\r\n" * n)
    with open("b.bin", "ab") as more:
        more.write(b"z")
    with open("b.bin", "rb") as inp:
        data = inp.read()
    os.remove("b.bin")
    return str(len(data)) + " " + str(data[len(data) - 1])


def invalid_utf8(n: int) -> str:
    with open("i.txt", "wb") as out:
        out.write(b"ok" * n + b"\xff")
    try:
        with open("i.txt", encoding="utf-8") as inp:
            return inp.read()
    except UnicodeDecodeError:
        return "UnicodeDecodeError"
    finally:
        os.remove("i.txt")


def missing(n: int) -> str:
    try:
        open("missing" + str(n) + ".txt")
    except FileNotFoundError as e:
        return "FileNotFoundError " + str(e.errno) + " " + e.filename
    return "none"


def missing_as_oserror(n: int) -> str:
    try:
        open("missing.txt", "r")
    except OSError as e:
        return "OSError " + str(e.errno) + " " + e.filename
    return "none"


def handler_order(n: int) -> str:
    try:
        if n > 4:
            open("absent.txt")
        return "opened nothing"
    except OSError:
        return "OSError first"
    except FileNotFoundError:
        return "never"


def exclusive(n: int) -> str:
    with open("x.txt", "x") as out:
        out.write("once")
    try:
        if n % 2 == 0:
            open("x.txt", "x")
        result = "created"
    except FileExistsError as e:
        result = "FileExistsError " + str(e.errno)
    os.remove("x.txt")
    return result


def directory(n: int) -> str:
    try:
        if n % 2 == 0:
            open(".")
        else:
            open(".", "w")
    except IsADirectoryError as e:
        return "IsADirectoryError " + str(e.errno)
    return "none"


def not_a_directory(n: int) -> str:
    with open("plain.txt", "w") as out:
        out.write("p")
    try:
        open("plain.txt/inner.txt")
        result = "none"
    except NotADirectoryError as e:
        result = "NotADirectoryError " + str(e.errno)
    os.remove("plain.txt")
    return result


def exists_remove(n: int) -> str:
    before = os.path.exists("y.txt")
    with open("y.txt", "w") as out:
        out.write("y")
    during = os.path.exists("y.txt")
    os.remove("y.txt")
    after = os.path.exists("y.txt")
    try:
        os.remove("y.txt")
        again = "removed"
    except FileNotFoundError:
        again = "missing"
    return str(before) + " " + str(during) + " " + str(after) + " " + again


def with_exception(n: int) -> str:
    f = open("w.txt", "w")
    try:
        with f:
            f.write("w")
            if n > 3:
                raise KeyError("k")
    except KeyError:
        pass
    closed = f.closed
    os.remove("w.txt")
    return str(closed)


def returning(n: int) -> str:
    with open("v.txt", "w") as out:
        out.write("v" * n)
        return "returned"


def with_return(n: int) -> str:
    result = returning(n)
    with open("v.txt") as inp:
        text = inp.read()
    os.remove("v.txt")
    return result + " " + text


def closed_file(n: int) -> str:
    f = open("c.txt", "w")
    f.close()
    os.remove("c.txt")
    try:
        f.write("late")
    except ValueError:
        return "ValueError"
    return "wrote"


def wrong_direction(n: int) -> str:
    with open("d.txt", "w") as out:
        try:
            out.read()
            result = "read"
        except OSError:
            result = "OSError"
    os.remove("d.txt")
    return result


def bad_mode(n: int) -> str:
    try:
        if n > 0:
            open("q.txt", "rw")
    except ValueError:
        return "ValueError"
    return "none"


def unknown_encoding(n: int) -> str:
    # CPython creates the file before it looks the encoding up; whether it does is no part of the outcome.
    try:
        if n > 0:
            open("k.txt", "w", encoding="klingon")
        result = "none"
    except LookupError:
        result = "LookupError"
    if os.path.exists("k.txt"):
        os.remove("k.txt")
    return result
