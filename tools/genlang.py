#!/usr/bin/env python3
"""Generate defaults/System/Language.Text from the P()/PS() prompt fallbacks in the C# sources.
Only AdeptX's own prompt numbers (1400+) are written; numbers below 1400 are AdeptXBBS's
originals and come from the sysop's own Language.Text when one is installed."""
import re, glob, os
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
pat = re.compile(r'\bPS?\((\d{4}),\s*"((?:[^"\\]|\\.)*)"')
found = {}
for f in sorted(glob.glob(os.path.join(root, 'src', '**', '*.cs'), recursive=True)):
    for m in pat.finditer(open(f, encoding='utf-8').read()):
        n = int(m.group(1))
        if n >= 1400 and n not in found:
            found[n] = m.group(2)
out = ["; ===================================================================",
       ";  Language.Text - AdeptXBBS for Windows prompts",
       ";  Format is identical to OS/2 AdeptXBBS:  #nnn starts an entry, each line may",
       ";  begin with [Str][Cvt][Mta][Ans][Asc][Clr][Log]... codes, {xx are meta variables.",
       ";  Numbers 1-1399 are AdeptXBBS's own prompt numbers: paste the entries from your",
       ";  OS/2 System\\Language.Text here to keep your customised prompts.",
       ";  Numbers 1400+ are prompts added by AdeptXBBS for Windows.",
       ";  A trailing ; keeps trailing spaces.",
       "; ==================================================================="]
for n in sorted(found):
    out.append(f"#{n}")
    out.append(f"[Cvt][Mta]{found[n]};")
dst = os.path.join(root, 'defaults', 'System', 'Language.Text')
open(dst, 'w', encoding='cp437', newline='').write("\r\n".join(out) + "\r\n")
print(f"{len(found)} prompts -> {dst}")
