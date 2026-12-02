"""Build the public Windows bundle, check its contents and write checksums."""
from pathlib import Path
import argparse
import hashlib
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
FILES = ("QuietTranslate.exe", "QuietTranslate.dll", "QuietTranslate.deps.json",
         "QuietTranslate.runtimeconfig.json", "Microsoft.Windows.SDK.NET.dll", "WinRT.Runtime.dll")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--no-restore", action="store_true")
    args = parser.parse_args()
    version = ET.parse(ROOT / "QuietTranslate.csproj").findtext(".//Version")
    if not version or any(c not in "0123456789." for c in version):
        parser.error("Invalid project version")
    dist = ROOT / "dist"
    runtime = dist / "publish"
    flags = ["--no-restore"] if args.no_restore else []
    subprocess.run([args.dotnet, "publish", str(ROOT / "QuietTranslate.csproj"), "-c", "Release",
                    "-r", "win-x64", "--self-contained", "false", "-o", str(runtime),
                    "-p:DebugType=None", "-p:DebugSymbols=false", "-p:ContinuousIntegrationBuild=true",
                    f"-p:PathMap={ROOT}=/_/QuietTranslate", *flags], cwd=ROOT, check=True)
    dependencies = (runtime / "QuietTranslate.deps.json").read_text(encoding="utf-8")
    if "NAudio" in dependencies:
        raise SystemExit("Local-only dependency in public build")
    package = dist / f"QuietTranslate-{version}-Windows-x64.zip"
    with zipfile.ZipFile(package, "w", zipfile.ZIP_DEFLATED) as archive:
        for name in FILES:
            archive.write(runtime / name, f"QuietTranslate/{name}")
        archive.write(ROOT / "README.md", "QuietTranslate/README.md")
        for path in (ROOT / "docs/images").glob("*.gif"):
            archive.write(path, "QuietTranslate/docs/images/" + path.name)
        archive.write(ROOT / "local-ocr/本机OCR教程.md", "QuietTranslate/local-ocr/本机OCR教程.md")
    subprocess.run([sys.executable, "tools/check_release_privacy.py", "--package", str(package)], cwd=ROOT, check=True)
    (dist / "SHA256SUMS.txt").write_text(
        hashlib.sha256(package.read_bytes()).hexdigest() + "  " + package.name + "\n", encoding="utf-8"
    )
    print(package)


if __name__ == "__main__":
    main()
