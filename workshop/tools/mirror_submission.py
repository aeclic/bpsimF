"""Validate and mirror workshop issue attachments without extracting or running mods."""

import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import tempfile
from datetime import datetime, timezone
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener, urlopen
from zipfile import ZipFile

LIMIT = 20 * 1024 * 1024
REPO = "aeclic/bpsim-workshop"
GITEE_RAW = f"https://gitee.com/{REPO}/raw/master/"
GITHUB_RAW = f"https://raw.githubusercontent.com/{REPO}/main/"
ATTACHMENT = re.compile(r"https://github\.com/user-attachments/files/[0-9]+/[^)\s<>]+\.zip", re.I)
MARKER = "<!-- bpsim-workshop-submission -->"
APPROVED = "workshop-approved"


class AttachmentRedirects(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        parsed = urlsplit(newurl)
        host = parsed.hostname or ""
        allowed = (
            host in {"github.com", "objects.githubusercontent.com", "github-repository-files.githubusercontent.com"}
            or host.startswith("github-production-") and host.endswith(".s3.amazonaws.com")
        )
        if parsed.scheme != "https" or not allowed or parsed.username or parsed.port not in (None, 443):
            raise ValueError("Unexpected attachment redirect")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def download(body):
    urls = set(ATTACHMENT.findall(body))
    if not body.lstrip().startswith(MARKER) or len(urls) != 1:
        raise ValueError("Use the workshop template and attach one ZIP")
    request = Request(urls.pop(), headers={"User-Agent": "BPSim Workshop"})
    with build_opener(AttachmentRedirects()).open(request, timeout=45) as response:
        packet = response.read(LIMIT + 1)
    if len(packet) > LIMIT:
        raise ValueError("Submission exceeds 20 MiB")
    return packet


def field(source, key, limit, optional=False):
    value = source.get(key)
    if optional and value in (None, ""):
        return ""
    if not isinstance(value, str) or not value.strip() or len(value) > limit:
        raise ValueError("Invalid field: " + key)
    return value.strip()


def load_packet(packet, number, login):
    with ZipFile(io.BytesIO(packet)) as archive:
        files = archive.infolist()
        names = set(archive.namelist())
        allowed = {"pack.json", "content.zip", "cover.png", "avatar.png"}
        if (len(names) != len(files) or not {"pack.json", "content.zip"} <= names <= allowed
                or sum(entry.file_size for entry in files) > LIMIT
                or archive.getinfo("pack.json").file_size > 65536):
            raise ValueError("Invalid submission archive")
        source = json.loads(archive.read("pack.json"))
        content = archive.read("content.zip")
        images = {name: archive.read(name) for name in sorted(names & {"cover.png", "avatar.png"})}
    for data in images.values():
        if len(data) > 2 * 1024 * 1024 or not data.startswith(b"\x89PNG\r\n\x1a\n"):
            raise ValueError("Cover and avatar must be PNG under 2 MiB")
    pack_id = field(source, "id", 64)
    version = field(source, "version", 36)
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,63}", pack_id) or not re.fullmatch(r"[0-9]{1,8}(?:\.[0-9]{1,8}){1,3}", version):
        raise ValueError("Invalid package id or version")
    kind = field(source, "contentType", 8)
    if kind not in ("addon", "save", "other"):
        raise ValueError("Unknown package type")
    with ZipFile(io.BytesIO(content)) as archive:
        files = archive.infolist()
        if sum(entry.file_size for entry in files) > 128 * 1024 * 1024:
            raise ValueError("Unpacked package exceeds 128 MiB")
        paths = []
        for entry in files:
            path = PurePosixPath(entry.filename.replace("\\", "/"))
            if path.is_absolute() or ".." in path.parts or ":" in str(path) or entry.flag_bits & 1:
                raise ValueError("Invalid file inside Mod ZIP")
            if not entry.is_dir():
                paths.append(str(path).lower())
        if kind == "addon" and not any(PurePosixPath(path).name in {"mod.xml", "manifest.json"} for path in paths):
            raise ValueError("Addons need a BPSim Mod.xml or manifest.json")
        if kind == "save" and not any(path.startswith("save/") for path in paths):
            raise ValueError("Save has no scene payload")
    digest = hashlib.sha256(content).hexdigest()
    metadata = {
        "id": pack_id, "version": version, "name": field(source, "name", 100),
        "author": field(source, "author", 100), "summary": field(source, "summary", 5000, optional=True),
        "bpVersion": field(source, "bpVersion", 64, optional=True), "contentType": kind,
        "devId": field(source, "devId", 64, optional=True), "sha256": digest, "size": len(content),
        "componentCode": str(int(digest[:6], 16)), "sourceIssue": number, "submitter": login,
        "requiresScript": any(path.endswith((".cs", ".dll", ".js", ".exe")) for path in paths),
        "affectsSimulation": True, "multiplayerSafe": False,
    }
    if kind == "save":
        info = source.get("save") or {}
        metadata["save"] = {"level": field(info, "level", 100), "version": field(info, "version", 12, optional=True)}
    return metadata, content, images


def write_json(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def stage(root, number, packet, metadata):
    folder = root / "submissions" / str(number)
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "submission.zip").write_bytes(packet)
    write_json(folder / "pack.json", metadata)


def release(root, metadata, content, images):
    relative = f"cache/{metadata['id']}/{metadata['version']}/"
    index_path = root / "index.json"
    index = json.loads(index_path.read_text(encoding="utf-8"))
    packs = index["packs"]
    for existing in packs:
        if existing["id"].casefold() != metadata["id"].casefold():
            continue
        if existing.get("submitter") != metadata["submitter"] or existing["id"] != metadata["id"]:
            raise ValueError("Mod id already belongs to another submission")
        if existing["version"] == metadata["version"] and existing["sha256"] != metadata["sha256"]:
            raise ValueError("This version already contains a different package")
    folder = root / relative
    folder.mkdir(parents=True, exist_ok=True)
    filename = f"{metadata['id']}-{metadata['version']}.zip"
    (folder / filename).write_bytes(content)
    item = dict(metadata, file=filename, url=relative + filename, packFilePath=relative + filename)
    item["mirrors"] = [GITEE_RAW + item["url"], GITHUB_RAW + item["url"]]
    for name, data in images.items():
        (folder / name).write_bytes(data)
    if "cover.png" in images:
        item.update(cover="cover.png", coverUrl=relative + "cover.png")
    if "avatar.png" in images:
        item["avatarUrl"] = relative + "avatar.png"
    write_json(folder / "pack.json", item)
    if item not in packs:
        index["packs"] = [p for p in packs if (p["id"], p["version"]) != (metadata["id"], metadata["version"])] + [item]
        write_json(index_path, index)


def git(root, *args, env=None, check=True):
    return subprocess.run(["git", *args], cwd=root, env=env, check=check)


def commit(root, message, branch, env=None):
    git(root, "add", "--", "index.json", "submissions")
    if (root / "cache").is_dir():
        git(root, "add", "--", "cache")
    if git(root, "diff", "--cached", "--quiet", check=False).returncode == 0:
        return
    git(root, "-c", "user.email=actions@users.noreply.github.com", "-c", "user.name=BPSim Workshop",
        "commit", "-m", message)
    git(root, "push", "origin", f"HEAD:{branch}", env=env)


def get_issue(number):
    url = f"https://api.github.com/repos/{REPO}/issues/{number}"
    request = Request(url, headers={"Authorization": "Bearer " + os.environ["GH_TOKEN"]})
    with urlopen(request, timeout=20) as response:
        return json.load(response)


def main():
    root = Path.cwd()
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    manual = os.environ["GITHUB_EVENT_NAME"] == "workflow_dispatch"
    with tempfile.TemporaryDirectory(prefix="bpsim-workshop-") as directory:
        temp = Path(directory)
        gitee = temp / "gitee"
        helper = temp / "askpass.sh"
        helper.write_text('#!/bin/sh\ncase "$1" in\n  *Username*) printf %s aeclic ;;\n  *) printf %s "$GITEE_TOKEN" ;;\nesac\n', encoding="utf-8")
        helper.chmod(0o700)
        env = {**os.environ, "GIT_ASKPASS": str(helper), "GIT_TERMINAL_PROMPT": "0"}
        if not env.get("GITEE_TOKEN"):
            raise ValueError("Gitee mirror secret is unavailable")
        git(temp, "clone", "--depth", "1", "--branch", "master", f"https://gitee.com/{REPO}.git", str(gitee), env=env)
        if manual and not int(event["inputs"]["issue"]):
            git(gitee, "push", "--dry-run", "origin", "HEAD:master", env=env)
            git(root, "push", "--dry-run", "origin", "HEAD:main")
            return
        number = int(event["inputs"]["issue"] if manual else event["issue"]["number"])
        issue = get_issue(number)
        approved = any(label["name"] == APPROVED for label in issue["labels"])
        pending = root / "submissions" / str(number) / "submission.zip"
        if approved and not pending.is_file():
            raise ValueError("Retry without approval to copy the attachment first")
        packet = pending.read_bytes() if approved else download(issue.get("body") or "")
        metadata, content, images = load_packet(packet, number, issue["user"]["login"])
        for destination in (root, gitee):
            stage(destination, number, packet, metadata)
            if approved:
                release(destination, metadata, content, images)
        message = ("Publish" if approved else "Receive") + f" workshop submission #{number}"
        commit(gitee, message, "master", env)
        commit(root, message, "main")


if __name__ == "__main__":
    main()
