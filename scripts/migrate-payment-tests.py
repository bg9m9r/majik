#!/usr/bin/env python3
"""Rewrite test code from ManaPayment(Sources) to the payment plan API (#4599).

Mechanical and safe to run again: a branch written before #4599 merges main,
runs this over its test projects and fixes what the compiler still reports.

    python scripts/migrate-payment-tests.py [paths...]

With no path it rewrites the test projects and Majik.TestSupport.
"""
import io
import os
import re
import sys

DEFAULT = ["Majik.Core.Tests", "Majik.Core.Api.Tests", "Majik.Bot.Tests", "Majik.Bot.Tests.Integration",
           "Majik.Server.Tests", "Majik.TestSupport", "Majik.Bot.Probes", "Majik.Console", "Majik.Server"]
MP = r"(?:global::)?(?:Majik\.Core\.Players\.Agents\.)?ManaPayment"
ANSWER = "PaymentAnswer"
PLAN = "PaymentPlan"


def balanced(text, start):
    """Index just past the parenthesis that closes the one at text[start]."""
    depth = 0
    for i in range(start, len(text)):
        if text[i] in "([{":
            depth += 1
        elif text[i] in ")]}":
            depth -= 1
            if depth == 0:
                return i + 1
    return -1


def unwrap_new(text, prefix_pattern, replacement):
    """`<prefix>new ManaPayment(X)` -> replacement(prefix match, X)."""
    out, pos = [], 0
    for m in re.finditer(prefix_pattern + r"new " + MP + r"\(", text):
        if m.start() < pos:
            continue
        end = balanced(text, m.end() - 1)
        if end < 0:
            continue
        inner = text[m.end():end - 1]
        rest = text[end:end + 40].lstrip()
        if rest.startswith("{"):
            continue  # an initialiser (PhyrexianLife): by hand
        out.append(text[pos:m.start()])
        out.append(replacement(m, inner))
        pos = end
    out.append(text[pos:])
    return "".join(out)


def migrate(text):
    s = text
    s = re.sub(MP + r"\.Cancelled", ANSWER + ".Cancelled", s)
    s = re.sub(r"(Mana:\s*)" + MP + r"\.Empty", r"\1" + PLAN + ".Empty", s)
    s = re.sub(r"(Mana:\s*)new " + MP + r"\(Array\.Empty<ICard>\(\)\)", r"\1" + PLAN + ".Empty", s)
    # A payment through the resolver: the sources themselves.
    lines = []
    for line in s.split("\n"):
        if re.search(r"\.Pay\(|\.ProduceFor\(|\.CanProduceFor\(|\.SacrificeChoicesFor\(", line):
            line = re.sub(MP + r"\.Empty", "Array.Empty<ICard>()", line)
            line = unwrap_new(line, r"", lambda m, inner: inner)
        lines.append(line)
    s = "\n".join(lines)
    # An agent's answer.
    s = re.sub(r"(QueueMana\(\s*)" + MP + r"\.Empty", r"\1" + ANSWER + ".Proposed", s)
    s = re.sub(r"((?:Task\.FromResult|ReturnsAsync|Returns)\(\s*)" + MP + r"\.Empty", r"\1" + ANSWER + ".Proposed", s)
    s = re.sub(r"(=>\s*)" + MP + r"\.Empty", r"\1" + ANSWER + ".Proposed", s)
    s = unwrap_new(s, r"QueueMana\(\s*", lambda m, inner: "QueueManaFrom(" + inner)
    s = unwrap_new(s, r"(?P<call>Task\.FromResult|ReturnsAsync)\(\s*",
                   lambda m, inner: ("Returns((GameContext _, PaymentRequest request, CancellationToken _) => "
                                     "Task.FromResult(request.AnswerFrom(" + inner + "))"
                                     if m.group("call") == "ReturnsAsync"
                                     else "Task.FromResult(request.AnswerFrom(" + inner + ")"))
    # The prompt itself.
    s = re.sub(r"Task<" + MP + r">(\s+)ChooseManaSourcesAsync\(\s*GameContext(\??) (\w+),\s*ManaCost \w+,",
               r"Task<" + ANSWER + r">\1ChoosePaymentAsync(GameContext\2 \3, PaymentRequest request,", s)
    s = re.sub(r"(ChooseManaSources(?:For)?Async\((?:[^;]*?))It\.IsAny<(?:Majik\.Core\.ValueObjects\.)?ManaCost>\(\)",
               r"\1It.IsAny<PaymentRequest>()", s, flags=re.S)
    s = re.sub(r"\bChooseManaSourcesAsync\b", "ChoosePaymentAsync", s)
    # A declaration that kept its parameter's name: only the type changes.
    s = re.sub(r"(ChoosePaymentAsync\(\s*(?:[\w\.]*\.)?GameContext\??\s+\w+,\s*)(?:Majik\.Core\.ValueObjects\.)?ManaCost(\s+\w+,)",
               r"\1PaymentRequest\2", s)
    s = re.sub(r"Task<" + MP + r">", "Task<" + ANSWER + ">", s)
    s = re.sub(r"TaskCompletionSource<" + MP + r">", "TaskCompletionSource<" + ANSWER + ">", s)
    # What is left of `new ManaPayment(X)` is an argument of a payment made
    # through the resolver, on a line of its own: the sources themselves.
    s = unwrap_new(s, r"", lambda m, inner: inner)
    # What is left of ManaPayment.Empty is a ChosenSpellParams argument.
    s = re.sub(MP + r"\.Empty", PLAN + ".Empty", s)
    if s != text and re.search(r"\b(PaymentAnswer|PaymentPlan|PaymentRequest)\b", s) \
            and "using Majik.Core.Payments;" not in s and "namespace Majik.Core.Payments" not in s:
        usings = list(re.finditer(r"^using [^\n(=]+;[ \t]*\r?$", s, flags=re.M))
        if usings:
            at = usings[-1].end()
            s = s[:at] + "\nusing Majik.Core.Payments;" + s[at:]
        else:
            s = "using Majik.Core.Payments;\n" + s
    return s


def main(paths):
    changed = 0
    for root in paths or DEFAULT:
        for folder, dirs, files in os.walk(root):
            dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
            for name in files:
                if not name.endswith(".cs"):
                    continue
                path = os.path.join(folder, name)
                with io.open(path, "rb") as f:
                    raw = f.read()
                encoding = "utf-8"
                try:
                    text = raw.decode(encoding)
                except UnicodeDecodeError:
                    encoding = "cp1252"
                    text = raw.decode(encoding)
                if "ManaPayment" not in text and "ChooseManaSources" not in text and "ChoosePaymentAsync" not in text:
                    continue
                new = migrate(text)
                if new != text:
                    with io.open(path, "wb") as f:
                        f.write(new.encode(encoding))
                    changed += 1
    print(f"{changed} files rewritten")


if __name__ == "__main__":
    main(sys.argv[1:])
