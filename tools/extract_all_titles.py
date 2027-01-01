import base64
import json
import os
import re
import struct
import UnityPy

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
CATALOG_PATH = os.path.join(BASE_DIR, "karinrpgx_Data", "StreamingAssets", "aa", "catalog.json")
CACHES_DIR = os.path.join(BASE_DIR, "karinrpgx_Data", "Caches")
OUT_PATH = os.path.join(BASE_DIR, "BepInEx", "config", "KarinStoryViewer_Titles.json")


def extract_title(text):
    event_title = None
    scene_title = None
    header_line = None

    for line in text.splitlines()[:30]:
        t = line.strip()
        if t.startswith("["):
            break
        m_ev = re.search(r"イベントタイトル[「：:\s\u3000]*(.+?)[」\s\u3000]*$", t)
        if m_ev:
            val = m_ev.group(1).strip("「」 \u3000★☆")
            if val:
                event_title = val
            continue
        m_ti = re.search(r"タイトル[「：:\s\u3000]+(.+?)[」\s\u3000]*$", t)
        if m_ti:
            val = m_ti.group(1).strip("「」 \u3000★☆")
            if val and val != "仮":
                scene_title = val
            continue
        if header_line is None and ("第" in t and "章" in t and "話" in t):
            hl = t.lstrip("/* \u3000")
            for rem in ("魔王カリンちゃんＲＰＧ", "魔王カリンちゃんRPG", "カリンちゃんＲＰＧ"):
                hl = hl.replace(rem, "")
            hl = hl.strip(" \u3000")
            if hl:
                header_line = hl

    if event_title and scene_title:
        return f"{event_title} / {scene_title}"
    return scene_title or event_title or header_line


def main():
    with open(CATALOG_PATH, "r", encoding="utf-8") as f:
        cat = json.load(f)

    internal_ids = cat["m_InternalIds"]
    bundle_ids = {i: os.path.basename(iid)[:-7] for i, iid in enumerate(internal_ids) if iid.endswith(".bundle")}
    key_bytes = base64.b64decode(cat["m_KeyDataString"])
    bucket_bytes = base64.b64decode(cat["m_BucketDataString"])
    entry_bytes = base64.b64decode(cat["m_EntryDataString"])

    def read_key(buf, off):
        ktype = buf[off]; off += 1
        if ktype == 0:
            slen = struct.unpack_from("<I", buf, off)[0]; off += 4
            return buf[off:off+slen].decode("ascii", errors="replace")
        elif ktype == 1:
            slen = struct.unpack_from("<I", buf, off)[0]; off += 4
            return buf[off:off+slen].decode("utf-16-le", errors="replace")
        return None

    num_entries = struct.unpack_from("<I", entry_bytes, 0)[0]
    entries = [struct.unpack_from("<7i", entry_bytes, 4 + i * 28) for i in range(num_entries)]
    num_buckets = struct.unpack_from("<I", bucket_bytes, 0)[0]
    buckets = []
    off = 4
    for _ in range(num_buckets):
        koff, ecount = struct.unpack_from("<ii", bucket_bytes, off); off += 8
        eidxs = struct.unpack_from(f"<{ecount}i", bucket_bytes, off); off += 4 * ecount
        buckets.append((read_key(key_bytes, koff), eidxs))

    hash_to_file = {}
    for d in os.listdir(CACHES_DIR):
        p = os.path.join(CACHES_DIR, d)
        if os.path.isdir(p):
            for h in os.listdir(p):
                dp = os.path.join(p, h, "__data")
                if os.path.isfile(dp):
                    hash_to_file[h] = dp

    titles = {}
    if os.path.isfile(OUT_PATH):
        try:
            with open(OUT_PATH, "r", encoding="utf-8") as f:
                titles = json.load(f)
        except Exception:
            titles = {}

    adv_prefix = "Assets/Scone/Bundle/Adventure/"
    scanned = 0
    for k, eidxs in buckets:
        if not isinstance(k, str) or not k.startswith(adv_prefix) or not k.endswith("/script.txt"):
            continue
        folder = k[len(adv_prefix):-len("/script.txt")]
        dep_idx = entries[eidxs[0]][2]
        if not (0 <= dep_idx < len(buckets)):
            continue
        for dei in buckets[dep_idx][1]:
            diid = entries[dei][0]
            if diid in bundle_ids and bundle_ids[diid] in hash_to_file:
                fp = hash_to_file[bundle_ids[diid]]
                try:
                    env = UnityPy.load(fp)
                    for obj in env.objects:
                        if obj.type.name == "TextAsset":
                            d = obj.read()
                            if d.m_Name == "script":
                                scanned += 1
                                t = extract_title(d.m_Script)
                                if t:
                                    titles[folder] = t
                                break
                except Exception:
                    pass
                break

    os.makedirs(os.path.dirname(OUT_PATH), exist_ok=True)
    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(titles, f, ensure_ascii=False, indent=2)
    print(f"Scanned {scanned} cached scripts -> saved {len(titles)} JP titles to {OUT_PATH}")


if __name__ == "__main__":
    main()
