"""最小限の S 式パーサ。原子は文字列のまま返し、リストは Python の list にする。"""

from __future__ import annotations

from typing import Union

SExp = Union[str, list["SExp"]]


class SExpError(ValueError):
    pass


def parse_all(text: str) -> list[SExp]:
    """トップレベルの S 式をすべて返す（`(a)(b) c` のような連結にも対応）。"""
    result: list[SExp] = []
    stack: list[list[SExp]] = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c == "(":
            stack.append([])
            i += 1
        elif c == ")":
            if not stack:
                raise SExpError(f"unbalanced ')' at {i}")
            done = stack.pop()
            (stack[-1] if stack else result).append(done)
            i += 1
        elif c.isspace() or c == "\0":
            i += 1
        else:
            j = i
            while j < n and text[j] not in "() \t\r\n\0":
                j += 1
            (stack[-1] if stack else result).append(text[i:j])
            i = j
    if stack:
        raise SExpError("unbalanced '(': missing ')'")
    return result


def parse(text: str) -> SExp:
    exprs = parse_all(text)
    if len(exprs) != 1:
        raise SExpError(f"expected exactly one expression, got {len(exprs)}")
    return exprs[0]
