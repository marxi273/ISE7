# Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
# SPDX-License-Identifier: GPL-3.0-or-later
"""Erzeugt THIRD-PARTY-NOTICES.txt aus den NuGet-Abhängigkeiten (obj/project.assets.json + NuGet-Cache),
den .NET-Laufzeitpaketen, PowerShell (third-party/) und den mitgelieferten Modulen (extra-modules/).
Nutzung (nach einem Build/Restore):  python3 tools/make-notices.py"""
import json, os, re, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
NUGET = os.environ.get("NUGET_PACKAGES") or os.path.expanduser("~/.nuget/packages")
SEP = "=" * 100

MIT = """Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE."""

BSD2 = """Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE."""

def read(p):
    with open(p, encoding="utf-8-sig", errors="replace") as f:
        return f.read().strip()

def block(title, text):
    return f"{SEP}\n{title}\n{SEP}\n\n{text.strip()}\n\n"

def packages():
    libs = {}
    for proj in ("src/ISE7", "src/ISE7.Pwsh"):
        a = json.load(open(os.path.join(ROOT, proj, "obj/project.assets.json")))
        for name, v in a["libraries"].items():
            if v.get("type") == "package":
                libs[name] = v["path"]
    return dict(sorted(libs.items(), key=lambda kv: kv[0].lower()))

def main():
    out = [
        "ISE7 – Hinweise zu Komponenten Dritter / Third-party notices\n\n"
        "ISE7 selbst: Copyright (c) 2026 Marcel Baumann-Marx (marxi273), GPL-3.0-or-later (siehe LICENSE.txt).\n"
        "Die folgenden mitgelieferten Komponenten gehören ihren jeweiligen Urhebern und stehen unter deren Lizenzen.\n"
        "The components listed below are owned by their respective authors and licensed under their own terms.\n\n"
    ]
    tp = os.path.join(ROOT, "third-party")
    out.append(block("PowerShell 7.6 (Microsoft.PowerShell.SDK) – MIT", read(os.path.join(tp, "PowerShell-LICENSE.txt"))))
    out.append(block("PowerShell 7.6 – Third-party notices", read(os.path.join(tp, "PowerShell-ThirdPartyNotices.txt"))))
    for pack in ("microsoft.netcore.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x64"):
        base = os.path.join(NUGET, pack)
        if not os.path.isdir(base):
            continue
        ver = sorted(os.listdir(base), key=lambda v: [int(x) if x.isdigit() else x for x in re.split(r"[.-]", v)])[-1]
        d = os.path.join(base, ver)
        for f in sorted(os.listdir(d)):
            if f.upper().startswith(("LICENSE", "THIRD-PARTY-NOTICES")):
                out.append(block(f".NET-Laufzeit {pack} {ver} – {f}", read(os.path.join(d, f))))
    notices = {}   # identische Third-party-Notices nur einmal ausgeben
    skip = re.compile(r"^runtime\.(android|linux|osx|maccatalyst|ios|tvos|freebsd|browser|wasi|illumos|solaris|win-arm64|win-x86)", re.I)
    for name, path in packages().items():
        if skip.match(name):
            continue
        d = os.path.join(NUGET, path)
        nuspec = next((f for f in os.listdir(d) if f.endswith(".nuspec")), None)
        t = read(os.path.join(d, nuspec)) if nuspec else ""
        cr = (re.search(r"<copyright>([^<]*)</copyright>", t) or [None, ""])[1].strip() or "Copyright (c) the respective authors"
        m = re.search(r'<license type="(\w+)">([^<]+)</license>', t)
        url = (re.search(r"<licenseUrl>([^<]+)</licenseUrl>", t) or [None, ""])[1]
        title = name.replace("/", " ")
        if name.lower().startswith("microsoft.management.infrastructure.runtime.win/"):
            title += " – NICHT in ISE7 enthalten; wird beim ersten Start direkt von nuget.org (Microsoft) geladen"
        if m and m.group(1) == "expression" and m.group(2) == "MIT":
            out.append(block(f"{title} – MIT", f"{cr}\n\n{MIT}"))
        elif m and m.group(1) == "expression" and m.group(2) == "BSD-2-Clause":
            out.append(block(f"{title} – BSD-2-Clause", f"{cr}\n\n{BSD2}"))
        elif m and m.group(1) == "file":
            out.append(block(f"{title} – {m.group(2)}", read(os.path.join(d, m.group(2)))))
        else:
            lic = next((f for f in os.listdir(d) if re.search(r"licen[cs]e", f, re.I) and f.endswith(".txt")), None)
            out.append(block(f"{title} – {url or 'siehe Paket'}", read(os.path.join(d, lic)) if lic else f"{cr}\nLizenz: {url}"))
        for f in os.listdir(d):
            if f.upper().startswith("THIRD-PARTY-NOTICES"):
                notices.setdefault(read(os.path.join(d, f)), []).append(title)
    for text, names in notices.items():
        out.append(block("Third-party notices für: " + ", ".join(names), text))
    em = os.path.join(ROOT, "extra-modules")
    for mod in sorted(os.listdir(em)) if os.path.isdir(em) else []:
        for ver in os.listdir(os.path.join(em, mod)):
            d = os.path.join(em, mod, ver)
            lic = next((f for f in os.listdir(d) if f.upper().startswith("LICENSE")), None)
            text = read(os.path.join(d, lic)) if lic else f"Copyright (c) Microsoft Corporation.\n\nMIT License\n\n{MIT}"
            out.append(block(f"PowerShell-Modul {mod} {ver} – MIT", text))
            for f in os.listdir(d):
                if re.match(r"(notice|thirdpartynotices)\.txt$", f, re.I):
                    out.append(block(f"PowerShell-Modul {mod} {ver} – {f}", read(os.path.join(d, f))))
    with open(os.path.join(ROOT, "THIRD-PARTY-NOTICES.txt"), "w", encoding="utf-8") as f:
        f.write("".join(out))
    print("THIRD-PARTY-NOTICES.txt:", sum(1 for x in out if x.startswith(SEP)), "Abschnitte")

if __name__ == "__main__":
    sys.exit(main())
