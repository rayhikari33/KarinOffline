import argparse
import base64
import concurrent.futures
import json
import os
import re
import struct
import sys
import time
import urllib.request

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
CATALOG_PATH = os.path.join(BASE_DIR, "karinrpgx_Data", "StreamingAssets", "aa", "catalog.json")
CACHES_DIR = os.path.join(BASE_DIR, "karinrpgx_Data", "Caches")


def parse_catalog_bundles(catalog_path):
    with open(catalog_path, "r", encoding="utf-8") as f:
        cat = json.load(f)

    internal_ids = cat["m_InternalIds"]
    entry_bytes = base64.b64decode(cat["m_EntryDataString"])
    extra_bytes = base64.b64decode(cat["m_ExtraDataString"])

    num_entries = struct.unpack_from("<I", entry_bytes, 0)[0]
    bundles = []
    seen = set()

    for i in range(num_entries):
        iid_idx, prov_idx, dep_idx, dep_hash, data_idx, pk_idx, rt_idx = struct.unpack_from(
            "<7i", entry_bytes, 4 + i * 28
        )
        if iid_idx < 0 or iid_idx >= len(internal_ids):
            continue
        url = internal_ids[iid_idx]
        if not (url.startswith("http://") or url.startswith("https://")) or not url.endswith(".bundle"):
            continue
        if data_idx < 0 or data_idx >= len(extra_bytes):
            continue

        # Unity SerializedObject format in m_ExtraDataString:
        # [1 byte type][1 byte asmLen][asmName][1 byte clsLen][clsName][4 bytes jsonByteLen][UTF-16-LE JSON]
        try:
            pos = data_idx
            pos += 1  # object type
            asm_len = extra_bytes[pos]
            pos += 1 + asm_len
            cls_len = extra_bytes[pos]
            pos += 1 + cls_len
            json_len = struct.unpack_from("<I", extra_bytes, pos)[0]
            pos += 4
            opt_json = extra_bytes[pos : pos + json_len].decode("utf-16-le")
            opts = json.loads(opt_json)
            bhash = opts.get("m_Hash") or os.path.basename(url)[:-7]
            bname = opts.get("m_BundleName")
            if not bname:
                continue
            key = (bname, bhash)
            if key in seen:
                continue
            seen.add(key)
            bundles.append((url, bname, bhash))
        except Exception:
            continue

    return bundles


def is_cached(bname, bhash):
    data_file = os.path.join(CACHES_DIR, bname, bhash, "__data")
    info_file = os.path.join(CACHES_DIR, bname, bhash, "__info")
    return os.path.isfile(data_file) and os.path.getsize(data_file) > 0 and os.path.isfile(info_file)


def download_one(item, retries=3):
    url, bname, bhash = item
    target_dir = os.path.join(CACHES_DIR, bname, bhash)
    data_path = os.path.join(target_dir, "__data")
    part_path = os.path.join(target_dir, "__data.part")
    info_path = os.path.join(target_dir, "__info")

    if is_cached(bname, bhash):
        return (True, 0, "cached")

    os.makedirs(target_dir, exist_ok=True)
    last_err = ""
    for attempt in range(retries):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "UnityPlayer/2021.3.45f2"})
            with urllib.request.urlopen(req, timeout=30) as resp:
                raw = resp.read()
            if not raw.startswith(b"UnityFS"):
                raise ValueError(f"Unexpected bundle header: {raw[:12]!r}")
            with open(part_path, "wb") as f:
                f.write(raw)
            os.replace(part_path, data_path)
            ts = int(time.time())
            with open(info_path, "wb") as f:
                f.write(f"-1\n{ts}\n1\n__data\n".encode("ascii"))
            return (True, len(raw), "ok")
        except Exception as e:
            last_err = str(e)
            if os.path.isfile(part_path):
                try:
                    os.remove(part_path)
                except OSError:
                    pass
            time.sleep(0.5 * (attempt + 1))

    return (False, 0, f"{url} -> {last_err}")


def main():
    parser = argparse.ArgumentParser(description="Pre-download all missing Karin RPG X Addressables bundles for 100% offline use.")
    parser.add_argument("--dry-run", action="store_true", help="Only count cached vs missing bundles without downloading.")
    parser.add_argument("--workers", type=int, default=12, help="Number of parallel download threads (default: 12).")
    args = parser.parse_args()

    if not os.path.isfile(CATALOG_PATH):
        print(f"ERROR: Catalog not found at {CATALOG_PATH}")
        sys.exit(1)

    print(f"Reading catalog: {CATALOG_PATH}")
    bundles = parse_catalog_bundles(CATALOG_PATH)
    missing = [b for b in bundles if not is_cached(b[1], b[2])]
    cached_count = len(bundles) - len(missing)

    print(f"Total remote bundles in catalog: {len(bundles)}")
    print(f"Already cached in Caches/:       {cached_count}")
    print(f"Missing (to download):           {len(missing)}")

    if args.dry_run or len(missing) == 0:
        if len(missing) == 0:
            print("All bundles are already cached locally! 100% offline ready.")
        return

    print(f"\nDownloading {len(missing)} missing bundles using {args.workers} threads...")
    start = time.time()
    done = 0
    failed = []
    total_bytes = 0

    with concurrent.futures.ThreadPoolExecutor(max_workers=args.workers) as ex:
        futures = {ex.submit(download_one, item): item for item in missing}
        for fut in concurrent.futures.as_completed(futures):
            ok, nbytes, msg = fut.result()
            done += 1
            if ok:
                total_bytes += nbytes
            else:
                failed.append(msg)
            if done % 25 == 0 or done == len(missing):
                elapsed = max(0.1, time.time() - start)
                mb = total_bytes / (1024 * 1024)
                speed = mb / elapsed
                print(
                    f"  [{done}/{len(missing)}]  {mb:.1f} MB downloaded  ({speed:.1f} MB/s)  failed={len(failed)}",
                    flush=True,
                )

    print("\n=== Download Complete ===")
    print(f"Succeeded: {len(missing) - len(failed)} / {len(missing)} ({total_bytes / (1024*1024):.1f} MB)")
    if failed:
        print(f"Failed ({len(failed)}):")
        for err in failed[:20]:
            print(" ", err)
        print("Re-run this script to retry failed bundles.")


if __name__ == "__main__":
    main()
