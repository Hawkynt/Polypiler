"""A small command-line tool on sys: its arguments, its two streams and its exit status (#1740)."""
import sys


def usage(problem: str) -> None:
    print("sys_tool:", problem, file=sys.stderr)
    print("usage: sys_tool [--count N] [--upper] [--sep S] [--exit CODE] WORD...", file=sys.stderr)


def describe(word: str) -> str:
    total = 0
    for c in word:
        total += ord(c)
    return str(len(word)) + "/" + str(total)


def is_number(text: str) -> bool:
    if len(text) == 0:
        return False
    for c in text:
        if ord(c) < 48 or ord(c) > 57:
            return False
    return True


def number(text: str) -> int:
    value = 0
    for c in text:
        value = value * 10 + ord(c) - 48
    return value


def shouted(word: str) -> str:
    result = ""
    for c in word:
        if 97 <= ord(c) <= 122:
            result += chr(ord(c) - 32)
        else:
            result += c
    return result


def shown(word: str) -> str:
    for c in word:
        if ord(c) > 127:
            return "<" + describe(word) + ">"
    return word


def exit_with(code: str) -> None:
    if code == "none":
        sys.exit(None)
    if code == "bare":
        sys.exit()
    if is_number(code):
        sys.exit(number(code))
    sys.exit(code)


def caught(code: int) -> str:
    try:
        sys.exit(code)
    except SystemExit as e:
        got = e.code
        if got is not None:
            return "caught " + str(got)
        return "caught None"
    return "not reached"


def not_an_exception(code: int) -> str:
    try:
        try:
            sys.exit(code)
        except Exception:
            return "caught as an Exception"
    except BaseException:
        return "caught as a BaseException"
    return "not reached"


def cleaned_up(code: int) -> str:
    steps = []
    try:
        try:
            sys.exit(code)
        finally:
            steps.append("finally")
    except SystemExit:
        steps.append("handler")
    return ",".join(steps)


def main() -> None:
    args = sys.argv[1:]
    print("program", sys.argv[0])
    print("arguments", len(args))
    count = 1
    upper = False
    sep = " "
    words: list[str] = []
    i = 0
    while i < len(args):
        arg = args[i]
        if arg == "--count" or arg == "--sep" or arg == "--exit":
            if i + 1 == len(args):
                usage(arg + " needs a value")
                sys.exit(2)
            value = args[i + 1]
            if arg == "--count":
                if not is_number(value):
                    usage("--count needs a number")
                    sys.exit(2)
                count = number(value)
            elif arg == "--sep":
                sep = value
            else:
                sys.stdout.write("exiting with " + value + "\n")
                exit_with(value)
            i += 2
        elif arg == "--upper":
            upper = True
            i += 1
        else:
            words.append(shown(shouted(arg) if upper else arg))
            i += 1

    for k in range(count):
        print(k, len(words), sep=sep, end=": ")
        print(*words, sep=sep)
    for word in words:
        print(describe(word))
    written = sys.stdout.write("written\n")
    sys.stderr.write("wrote " + str(written) + "\n")
    sys.stdout.flush()
    platform = sys.platform
    print("platform known", platform == "linux" or platform == "win32" or platform == "darwin")
    print("maxsize", sys.maxsize, sys.maxsize + 1 > sys.maxsize)
    print("version", sys.version_info >= (3, 8), sys.version_info[0])
    print(caught(len(words)))
    print(not_an_exception(4))
    print(cleaned_up(5))
    print()
    if len(words) == 0:
        usage("no words")
        sys.exit(1)


if __name__ == "__main__":
    main()
