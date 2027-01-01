#!/usr/bin/env bash
# © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

set -euo pipefail

if [[ $# -lt 2 ]]; then
  echo "Usage: $0 <source_dll_path> <dest_modules_skadi_dir> [license_path] [copyright_path]" >&2
  exit 2
fi

SRC_DLL="$1"
DEST_DIR="$2"
SRC_LIC="${3:-}"
SRC_COPY="${4:-}"

if [[ ! -f "$SRC_DLL" ]]; then
  echo "ERROR: Source DLL not found: $SRC_DLL" >&2
  exit 1
fi

SIZE_BYTES="$(wc -c < "$SRC_DLL" | tr -d ' ')"
MAGIC="$(head -c 2 "$SRC_DLL")"
if [[ "$SIZE_BYTES" -lt 4096 || "$MAGIC" != "MZ" ]]; then
  echo "ERROR: '$SRC_DLL' failed PE binary validation (size=$SIZE_BYTES)." >&2
  exit 1
fi

mkdir -p "$DEST_DIR"
TARGET_DLL="${DEST_DIR}/MacSkua.Skadi.dll"
TMP_DLL="$(mktemp "${DEST_DIR}/.MacSkua.Skadi.dll.staging.XXXXXX")"
trap 'rm -f "$TMP_DLL"' EXIT

cp "$SRC_DLL" "$TMP_DLL"
chmod 644 "$TMP_DLL"
mv -f "$TMP_DLL" "$TARGET_DLL"
trap - EXIT

if [[ -n "$SRC_LIC" && -f "$SRC_LIC" ]]; then
  TMP_LIC="$(mktemp "${DEST_DIR}/.LICENSE-SKADI.XXXXXX")"
  cp "$SRC_LIC" "$TMP_LIC"
  chmod 644 "$TMP_LIC"
  mv -f "$TMP_LIC" "${DEST_DIR}/LICENSE-SKADI"
fi

if [[ -n "$SRC_COPY" && -f "$SRC_COPY" ]]; then
  TMP_COPY="$(mktemp "${DEST_DIR}/.COPYRIGHT-SKADI.XXXXXX")"
  cp "$SRC_COPY" "$TMP_COPY"
  chmod 644 "$TMP_COPY"
  mv -f "$TMP_COPY" "${DEST_DIR}/COPYRIGHT-SKADI.md"
fi

xattr -cr "$DEST_DIR" 2>/dev/null || true
echo "Atomically installed MacSkua.Skadi.dll ($SIZE_BYTES bytes) -> $TARGET_DLL"
