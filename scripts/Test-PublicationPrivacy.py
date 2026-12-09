"""Scan the current publication tree and NuGet archives. Findings never print matched values."""

import argparse
from io import BytesIO
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
import subprocess
from zipfile import ZipFile, is_zipfile


ROOT = Path(__file__).resolve().parent.parent
PRIVATE_PATH = re.compile(
    r"""(?ix)
    (?<![\w/]) (?:file:///? )? [a-z]:[/\\]+ (?=[\w.$~-]+(?:[/\\\s"'<>\x00)]|$))
    | (?<![\w/]) /(?:Users|home|mnt/[a-z]|private/var/folders)/[^/'"\s]+
    | \\\\[^\\\s]+\\(?:Users|home|[a-z]\$)\\
    """
)
# These literal paths are test inputs for parsing or rejection.
SYNTHETIC_PATHS = {
    "tests/AI.Tests/Chat/ConversationMarkdownCodecTests.cs": str(PureWindowsPath("C:" + "/", "private", "snapshot")),
    "tests/Chat.Tests/ChatCommandLineParserTests.cs": str(PureWindowsPath("E:" + "/", "My Models")),
    "tests/Core.Tests/Utilities/MimeTypeTests.cs": str(PureWindowsPath("C:" + "/", "path", "to", "document.json")),
    "tests/Fixtures/MarkdownConversationFixture.cs": str(PureWindowsPath("C:" + "/", "private", "original")),
    "tests/Storage.Sqlite.Tests/StoreMarkdownImportTests.cs": str(PurePosixPath("C:" + "/", "outside.md")),
}
CREDENTIAL = re.compile(
    r"""(?ix)
    -----BEGIN\ (?:[A-Z0-9]+\ )*PRIVATE\ KEY-----
    | \b(?:sk-(?:proj-|ant-)?[A-Za-z0-9_-]{22,}|AIza[A-Za-z0-9_-]{35}
        |gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{32,}
        |AKIA[A-Z0-9]{16}|xox[baprs]-[A-Za-z0-9-]{15,})\b
    | (?m:^[ \t]*(?:[A-Z0-9_]*(?:API_KEY|ACCESS_TOKEN|CLIENT_SECRET|PASSWORD))\s*=[ \t]*[^\s\#]{16,})
    | https?://[^/\s:@]+:[^/\s@]+@
    """
)


def is_private_file(path):
    parts = PurePosixPath(path.lower()).parts
    name = parts[-1]
    return (
        {".vs", ".idea", ".vscode"}.intersection(parts)
        or name.endswith((".env", ".suo", ".user", ".rsuser", ".userosscache", ".sln.docstates", ".userprefs"))
        or (name.startswith(".env.") and name != ".env.example")
        or name == "launchsettings.json"
    )


def scan_archive(archive, label):
    findings = []
    with ZipFile(archive) as zip_file:
        if zip_file.comment:
            findings += scan_bytes(zip_file.comment, f"{label} ZIP comment")
        for entry in zip_file.infolist():
            if entry.is_dir():
                continue
            location = f"{label}:{entry.filename}"
            if is_private_file(entry.filename):
                findings.append((location, "environment or IDE file"))
            findings += scan_bytes(entry.filename.encode(), location)
            data = zip_file.read(entry)
            if data.startswith(b"PK") and is_zipfile(BytesIO(data)):
                findings += scan_archive(BytesIO(data), location)
            else:
                findings += scan_bytes(data, location, SYNTHETIC_PATHS.get(entry.filename))
    return findings


def scan_bytes(data, location, path_example=None):
    # .NET assemblies also store user strings as UTF-16LE, sometimes at odd offsets.
    texts = [data.decode("utf-8", errors="replace")]
    if b"\0" in data:
        texts.extend(data[offset:].decode("utf-16-le", errors="replace") for offset in (0, 1))
    findings = []
    if any(CREDENTIAL.search(text) for text in texts):
        findings.append((location, "possible credential"))
    for text in texts:
        if path_example:
            text = text.replace(f'"{path_example}"', '""')
        if PRIVATE_PATH.search(text):
            findings.append((location, "absolute machine path"))
            break
    return findings


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--commit", default="HEAD", help="Git commit or tree to scan")
    parser.add_argument("packages", nargs="+", type=Path, help="Fresh .nupkg files with adjacent .snupkg files")
    args = parser.parse_args()
    tree = subprocess.check_output(["git", "ls-tree", "-rz", "--name-only", args.commit], cwd=ROOT)
    findings = [
        (name, "tracked environment or IDE file")
        for name in tree.decode("utf-8").split("\0") if name and is_private_file(name)
    ]
    source = subprocess.check_output(["git", "archive", "--format=zip", args.commit], cwd=ROOT)
    findings += scan_archive(BytesIO(source), args.commit)
    for package in args.packages:
        for archive in (package, package.with_suffix(".snupkg")):
            findings += scan_archive(archive, archive.name)
    if findings:
        for location, kind in sorted(set(findings)):
            print(f"{kind}: {location}")
        return 1
    print(f"Privacy scan passed for {args.commit}, {len(args.packages)} NuGet package(s), and their symbols.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
