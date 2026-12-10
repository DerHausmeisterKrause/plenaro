#!/usr/bin/env python3
"""Prevent accidental publication of internal infrastructure identifiers.

This generic guard deliberately contains no real internal names or domains.
Code review must additionally check for organization-specific public domains,
person names, screenshots, certificate names and instance-specific addresses.
"""
from __future__ import annotations

import pathlib
import re
import subprocess
import sys
from urllib.parse import urlsplit

ROOT = pathlib.Path(__file__).resolve().parents[1]
EXCLUDED = {".svg", ".png", ".jpg", ".jpeg", ".gif", ".ico", ".woff", ".woff2", ".pdf", ".lock"}
SUSPICIOUS = [
    ("private DNS suffix", re.compile(
        rb"(?i)\b(?:[a-z0-9][a-z0-9_-]*\.)+(?:local|lan|corp|internal)\b")),
    ("non-example credential URL", re.compile(
        rb"(?i)https?://[^/\s'\"\x00]+:[^/\s'\"\x00]+@[^/\s'\"\x00]+")),
    ("embedded private key", re.compile(
        rb"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----")),
]

# Only documented integration/vendor endpoints and reserved example hosts
# may be hardcoded in application code, config, docs or test fixtures.
# This intentionally contains no deployment-specific domains or names.
PUBLIC_SUFFIXES = (
    "github.com", "github.io", "githubusercontent.com", "microsoft.com",
    "microsoftonline.com", "microsoftonline-p.com", "office.com", "office365.com",
    "outlook.live.com", "cloud.microsoft", "windows.net", "npmjs.org",
    "nuget.org", "docker.com", "docker.io", "debian.org", "ubuntu.com",
    "znuny.org", "otrs.com", "atlassian.com", "clamav.net", "mozilla.org",
    "w3.org", "openxmlformats.org", "purl.org", "ietf.org", "rfc-editor.org",
    "letsencrypt.org", "openssl.org", "curl.se", "nodejs.org", "apache.org",
    "fontawesome.com", "lucide.dev", "googleapis.com", "gstatic.com",
    "jsdelivr.net", "schema.org", "schemas.microsoft.com",
)
EXAMPLE_SUFFIXES = ("example.com","example.org","example.net","example.invalid",
                    "invalid","test","example","localhost")
HOST_LITERAL = re.compile(
    rb"(?i)(?:https?://(?:[^/\s'\"<>]+@)?|(?<=[a-z0-9._%+-])@)"
    rb"([a-z0-9][a-z0-9.-]*\.[a-z][a-z0-9-]*)(?![a-z0-9.-])"
)

def allowed_host(host: str) -> bool:
    host = host.lower().rstrip(".")
    return any(host == suffix or host.endswith("." + suffix)
               for suffix in PUBLIC_SUFFIXES + EXAMPLE_SUFFIXES)

def main() -> int:
    result = subprocess.run(
        ["git", "ls-files", "-z"], cwd=ROOT, capture_output=True, check=True
    )
    findings = []
    checked = 0
    for pathbytes in result.stdout.split(b"\x00"):
        if not pathbytes:
            continue
        rel = pathlib.Path(pathbytes.decode("utf-8"))
        if rel.suffix.lower() in EXCLUDED:
            continue
        try:
            content = (ROOT / rel).read_bytes()
        except (FileNotFoundError, PermissionError):
            continue
        if b"\x00" in content[:8192]:
            continue
        checked += 1
        for match in HOST_LITERAL.finditer(content):
            host = match.group(1).decode("ascii").lower()
            if not allowed_host(host):
                line = content.count(b"\n", 0, match.start()) + 1
                findings.append(f"{rel}:{line}: unapproved literal URL/email host")
        for label, pattern in SUSPICIOUS:
            for match in pattern.finditer(content):
                # Test fixtures may deliberately contain synthetic userinfo
                # URLs, provided the destination is an RFC example/invalid host.
                if label == "non-example credential URL":
                    host = urlsplit(match.group().decode("utf-8", "replace")).hostname or ""
                    if host.endswith((".example.invalid", ".example.com",
                                      ".example.org", ".example.net")):
                        continue
                findings.append(f"{rel}: {label}")
                break
    if findings:
        print("Internal data must not be committed. Replace with generic examples:")
        print("\n".join(findings))
        return 1
    print(f"Public repository guard: {checked} tracked text files checked; no prohibited host/key/credential patterns found.")
    return 0

if __name__ == "__main__":
    sys.exit(main())
