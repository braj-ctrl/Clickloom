# SPDX-License-Identifier: AGPL-3.0-or-later
"""Packs SearXNG with its own copy of Python, so it runs on Windows without Docker.

Runs on Linux or Windows. Needs only Python with pip, and internet access.
Usage: python build.py <output folder> [SearXNG commit or branch]
"""
import io, pathlib, shutil, subprocess, sys, tarfile, tempfile, urllib.request, zipfile

PYTHON = "3.13.17"
PWD_IMPORT = "import pwd\n"
PWD_OPTIONAL = "try:\n    import pwd\nexcept ImportError:  # changed for Windows, which has no pwd module\n    pwd = None\n"


def get(url):
    with urllib.request.urlopen(url) as r:
        return r.read()


def main(out, ref):
    out = pathlib.Path(out).resolve()
    if out.exists():
        shutil.rmtree(out)
    site = out / "python" / "Lib" / "site-packages"

    with zipfile.ZipFile(io.BytesIO(get(f"https://api.nuget.org/v3-flatcontainer/python/{PYTHON}/python.{PYTHON}.nupkg"))) as z:
        for n in z.namelist():
            if n.startswith("tools/") and not n.startswith(("tools/include", "tools/libs", "tools/Lib/test", "tools/Lib/ensurepip", "tools/Lib/site-packages", "tools/Lib/idlelib", "tools/Lib/tkinter")):
                p = out / "python" / n.removeprefix("tools/")
                p.parent.mkdir(parents=True, exist_ok=True)
                p.write_bytes(z.read(n))

    archive = get(f"https://codeload.github.com/searxng/searxng/tar.gz/{ref}")
    with tempfile.TemporaryDirectory() as tmp, tarfile.open(fileobj=io.BytesIO(archive)) as t:
        root = t.getnames()[0]
        # utils/ holds file names with ":", which Windows does not allow. It is not needed to run.
        t.extractall(tmp, [m for m in t.getmembers() if m.name.startswith((f"{root}/searx/", f"{root}/requirements", f"{root}/LICENSE"))], filter="data")
        src = pathlib.Path(tmp) / root

        db = src / "searx" / "valkeydb.py"
        text = db.read_text(encoding="utf-8")
        if text.count(PWD_IMPORT) != 1:
            sys.exit("SearXNG's valkeydb.py has changed. Check the Windows patch.")
        db.write_text(text.replace(PWD_IMPORT, PWD_OPTIONAL), encoding="utf-8", newline="\n")

        subprocess.run([sys.executable, "-m", "pip", "install", "-q", "--target", site, "--platform", "win_amd64", "--python-version", "3.13", "--implementation", "cp",
                        "--only-binary=:all:", "--no-compile", "-r", src / "requirements.txt", "-r", src / "requirements-server.txt"], check=True)
        shutil.copytree(src / "searx", site / "searx", dirs_exist_ok=True)
        # The AGPL asks that everyone who gets the program can also get this exact source.
        shutil.copy(src / "LICENSE", out / "SEARXNG-LICENSE.txt")
    (out / "searxng-source.tar.gz").write_bytes(archive)
    here = pathlib.Path(__file__).parent
    for f in ("run.py", "settings.yml", "build.py"):
        shutil.copy(here / f, out / f)
    (out / "SOURCE.txt").write_text(
        f"SearXNG ({ref}) is free software under the AGPL-3.0 licence: see SEARXNG-LICENSE.txt.\n"
        "Its complete source code is in searxng-source.tar.gz. build.py makes the one change for Windows.\n", encoding="utf-8")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else "master")
