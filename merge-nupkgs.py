#!/usr/bin/env python3
# Unless explicitly stated otherwise all files in this repository are licensed under the Apache-2.0 License.
# This product includes software developed at Datadog (https://www.datadoghq.com/)
# Copyright 2026 - Present Datadog, Inc.
#
# merge-nupkgs.py
#
# Merges a .NET 10 SDK .nupkg (carrying net9.0-* and net10.0-* TFMs) into a
# .NET 11 SDK .nupkg (carrying net11.0-* TFMs) to produce a single multi-targeted
# .nupkg containing all three target framework bands.
#
# Why this is needed: the .NET 11 MAUI workload no longer ships net9.0-ios or
# net9.0-android packs (NETSDK1202), and the .NET 10 SDK cannot restore projects
# targeting net11.0-* (NETSDK1139). build.sh therefore packs each project twice
# (under SDK 10.0.4xx and SDK 11.0.1xx) and merges the resulting packages here.
#
# Usage:
#   python3 merge-nupkgs.py <sdk11.nupkg> <sdk10.nupkg> <output.nupkg>

import os
import re
import sys
import xml.etree.ElementTree as ET
import zipfile


TFM_SCOPED_RE = re.compile(r"^(lib/|buildTransitive/net[^/]+/|build/net[^/]+/)")


def find_nuspec(zf, path):
    nuspecs = [name for name in zf.namelist() if name.endswith(".nuspec") and "/" not in name]
    if len(nuspecs) != 1:
        raise RuntimeError(f"Expected exactly 1 root .nuspec in {path}, found {nuspecs}")
    return nuspecs[0]


def xml_namespace(tag):
    if tag.startswith("{") and "}" in tag:
        return tag[1:].split("}", 1)[0]
    return ""


def merge_nuspecs(base_bytes, extra_bytes, base_path, extra_path):
    base_root = ET.fromstring(base_bytes)
    extra_root = ET.fromstring(extra_bytes)

    ns = xml_namespace(base_root.tag)
    extra_ns = xml_namespace(extra_root.tag)
    if ns != extra_ns:
        raise RuntimeError(
            f"Mismatched .nuspec namespaces between {base_path} ({ns}) and {extra_path} ({extra_ns})"
        )
    if ns:
        ET.register_namespace("", ns)

    q = lambda name: f"{{{ns}}}{name}" if ns else name

    base_meta = base_root.find(q("metadata"))
    extra_meta = extra_root.find(q("metadata"))
    if base_meta is None or extra_meta is None:
        raise RuntimeError("Missing <metadata> element in .nuspec")

    for field in ("id", "version"):
        b_val = (base_meta.findtext(q(field)) or "").strip()
        e_val = (extra_meta.findtext(q(field)) or "").strip()
        if b_val != e_val:
            raise RuntimeError(
                f"Mismatched <{field}> between {base_path} ({b_val}) and {extra_path} ({e_val})"
            )

    extra_deps = extra_meta.find(q("dependencies"))
    if extra_deps is not None:
        base_deps = base_meta.find(q("dependencies"))
        if base_deps is None:
            base_deps = ET.SubElement(base_meta, q("dependencies"))

        existing_tfms = {
            g.attrib.get("targetFramework")
            for g in base_deps.findall(q("group"))
        }

        for group in extra_deps.findall(q("group")):
            tfm = group.attrib.get("targetFramework")
            if tfm in existing_tfms:
                raise RuntimeError(
                    f"Duplicate <group targetFramework='{tfm}'> found in both {base_path} and {extra_path}"
                )
            base_deps.append(group)
            existing_tfms.add(tfm)

    return ET.tostring(base_root, encoding="utf-8", xml_declaration=True)


def merge_content_types(base_bytes, extra_bytes):
    base_root = ET.fromstring(base_bytes)
    extra_root = ET.fromstring(extra_bytes)

    ns = xml_namespace(base_root.tag)
    if ns:
        ET.register_namespace("", ns)

    q = lambda name: f"{{{ns}}}{name}" if ns else name

    existing_exts = {
        (elem.attrib.get("Extension") or "").lower()
        for elem in base_root.findall(q("Default"))
    }
    existing_parts = {
        (elem.attrib.get("PartName") or "").lower()
        for elem in base_root.findall(q("Override"))
    }

    for elem in extra_root.findall(q("Default")):
        ext = (elem.attrib.get("Extension") or "").lower()
        if ext and ext not in existing_exts:
            base_root.append(elem)
            existing_exts.add(ext)

    for elem in extra_root.findall(q("Override")):
        part = (elem.attrib.get("PartName") or "").lower()
        if part and part not in existing_parts:
            base_root.append(elem)
            existing_parts.add(part)

    return ET.tostring(base_root, encoding="utf-8", xml_declaration=True)


def merge_nupkgs(sdk11_path, sdk10_path, output_path):
    with zipfile.ZipFile(sdk11_path, "r") as z11, zipfile.ZipFile(sdk10_path, "r") as z10:
        nuspec11 = find_nuspec(z11, sdk11_path)
        nuspec10 = find_nuspec(z10, sdk10_path)
        if nuspec11 != nuspec10:
            raise RuntimeError(f"Mismatched .nuspec names: {nuspec11} vs {nuspec10}")

        merged_nuspec = merge_nuspecs(
            z11.read(nuspec11), z10.read(nuspec10), sdk11_path, sdk10_path
        )

        content_types_name = "[Content_Types].xml"
        merged_content_types = None
        if content_types_name in z11.namelist() and content_types_name in z10.namelist():
            merged_content_types = merge_content_types(
                z11.read(content_types_name), z10.read(content_types_name)
            )

        base_names = set(z11.namelist())
        extra_entries = []
        for info in z10.infolist():
            if info.is_dir():
                continue
            if TFM_SCOPED_RE.match(info.filename):
                if info.filename in base_names:
                    raise RuntimeError(
                        f"Colliding TFM-scoped entry '{info.filename}' present in both "
                        f"{sdk11_path} and {sdk10_path}"
                    )
                extra_entries.append((info, z10.read(info.filename)))

        out_dir = os.path.dirname(os.path.abspath(output_path))
        os.makedirs(out_dir, exist_ok=True)
        tmp_path = output_path + ".tmp"

        try:
            with zipfile.ZipFile(tmp_path, "w", compression=zipfile.ZIP_DEFLATED) as zout:
                for info in z11.infolist():
                    if info.is_dir():
                        continue
                    if info.filename == nuspec11:
                        zout.writestr(info, merged_nuspec)
                    elif info.filename == content_types_name and merged_content_types is not None:
                        zout.writestr(info, merged_content_types)
                    else:
                        zout.writestr(info, z11.read(info.filename))

                for info, data in extra_entries:
                    zout.writestr(info, data)

            os.replace(tmp_path, output_path)
        except Exception:
            if os.path.exists(tmp_path):
                os.remove(tmp_path)
            raise


def main():
    if len(sys.argv) != 4:
        print("Usage: merge-nupkgs.py <sdk11.nupkg> <sdk10.nupkg> <output.nupkg>", file=sys.stderr)
        sys.exit(2)

    sdk11_path, sdk10_path, output_path = sys.argv[1], sys.argv[2], sys.argv[3]
    for p in (sdk11_path, sdk10_path):
        if not os.path.isfile(p):
            print(f"Error: input package not found: {p}", file=sys.stderr)
            sys.exit(1)

    try:
        merge_nupkgs(sdk11_path, sdk10_path, output_path)
    except Exception as exc:
        print(f"Error merging packages: {exc}", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()
