using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UnityEngine;

namespace KarinStoryViewer
{
    public enum SceneCategory
    {
        All,
        Seasonal,
        Chara,
        Dress,
        Main,
        Event,
        Interaction,
        Tsuioku,
        Promotion,
        Other
    }

    public enum SortMode
    {
        Newest,
        Name,
        Oldest
    }

    public class StoryEntry
    {
        public string FullKey { get; set; }
        public string RelativePath { get; set; }
        public string FolderPath { get; set; }
        public string BaseTitle { get; set; }      // Clean structured title (e.g. "Part 2 Ch.10 - Ep. 5B (Post)" or "Airi (New Year) - Ep. 3 [R-18]")
        public string JpTitle { get; set; }        // Extracted Japanese title from script.txt if available
        public string DisplayName { get; set; }    // Combined display title
        public string CharaTag { get; set; }
        public string ThumbnailKey { get; set; }
        public SceneCategory Category { get; set; }
        public bool IsAdult { get; set; }
        public bool HasSpine { get; set; }
        public bool HasCg { get; set; }
        public bool IsCached { get; set; }
        public string SearchText { get; set; }
        public long PrimaryNum { get; set; }
        public long SecondaryNum { get; set; }
        public int CatalogIndex { get; set; }

        public void RebuildDisplayName()
        {
            var badges = new List<string>();
            if (IsAdult) badges.Add("R-18");
            if (HasSpine) badges.Add("Spine");
            if (HasCg) badges.Add("CG");

            string badgeStr = badges.Count > 0 ? $"  [{string.Join(" | ", badges)}]" : "";
            string jpStr = !string.IsNullOrEmpty(JpTitle) ? $"  -  {JpTitle}" : "";
            DisplayName = $"{BaseTitle}{jpStr}{badgeStr}";
            SearchText = $"{FolderPath} {CharaTag} {BaseTitle} {JpTitle} {(IsAdult ? "adult r18 r-18 h" : "")} {(HasSpine ? "spine" : "")} {(HasCg ? "cg" : "")}".ToLowerInvariant();
        }
    }

    public static class CatalogIndexer
    {
        private const string AdvPrefix = "Assets/Scone/Bundle/Adventure/";
        private const string CharaIconPrefix = "Assets/Scone/Bundle/Character/Icon/";
        private const string DressIconPrefix = "Assets/Scone/Bundle/Dress/IconSquare/dress_";
        private const string RecallIconPrefix = "Assets/Scone/Bundle/Story/RecallStory/";
        private const string MainIconPrefix = "Assets/Scone/Bundle/QuestSelect/QuestTop/Main/";
        private const string BuildingIconPrefix = "Assets/Scone/Bundle/World/Icon/Building/building_";

        private static readonly Dictionary<string, string> VariantPrettyNames = new(StringComparer.OrdinalIgnoreCase)
        {
            { "newyear", "New Year" },
            { "sum", "Summer" },
            { "xmas", "Christmas" },
            { "hw", "Halloween" },
            { "kimono", "Kimono" },
            { "collab", "Collab" },
            { "hinomoto", "Hinomoto" },
            { "magical", "Magical" },
            { "pajama", "Pajama" },
            { "wk", "WK" },
            { "adl", "Adult" },
            { "pillow", "Pillow" },
            { "dress", "Dress" },
            { "poppoll", "Pop Poll" },
            { "srv", "Service" },
            { "bride", "Bride" },
            { "maid", "Maid" },
            { "bunny", "Bunny" },
            { "idol", "Idol" },
            { "val", "Valentine" },
            { "wd", "White Day" },
            { "anniv", "Anniversary" },
            { "gym", "Gym" },
        };

        public static List<StoryEntry> LoadFromLocalCatalog(Dictionary<string, string> jpTitles, out string statusMsg)
        {
            var results = new List<StoryEntry>();
            try
            {
                string catalogPath = null;
                string portableCatalog = Path.Combine(Application.streamingAssetsPath, "aa", "catalog.json");
                if (File.Exists(portableCatalog))
                {
                    catalogPath = portableCatalog;
                }
                else
                {
                    string addrDir = Path.Combine(Application.persistentDataPath, "com.unity.addressables");
                    if (Directory.Exists(addrDir))
                    {
                        var catalogFiles = Directory.GetFiles(addrDir, "catalog_*.json")
                            .OrderByDescending(File.GetLastWriteTimeUtc)
                            .ToArray();
                        if (catalogFiles.Length > 0)
                            catalogPath = catalogFiles[0];
                    }
                }

                if (string.IsNullOrEmpty(catalogPath))
                {
                    statusMsg = "No catalog.json found in StreamingAssets/aa or persistentDataPath";
                    return results;
                }

                string jsonText = File.ReadAllText(catalogPath, Encoding.UTF8);

                var cachedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string cachesDir = Path.Combine(Application.dataPath, "Caches");
                if (Directory.Exists(cachesDir))
                {
                    foreach (var d in Directory.EnumerateDirectories(cachesDir))
                    {
                        try
                        {
                            foreach (var h in Directory.EnumerateDirectories(d))
                            {
                                if (File.Exists(Path.Combine(h, "__data")))
                                    cachedHashes.Add(Path.GetFileName(h));
                            }
                        }
                        catch { }
                    }
                }

                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;

                var internalIds = new List<string>();
                foreach (var el in root.GetProperty("m_InternalIds").EnumerateArray())
                    internalIds.Add(el.GetString() ?? "");

                var bundleIdxToHash = new Dictionary<int, string>();
                for (int i = 0; i < internalIds.Count; i++)
                {
                    var iid = internalIds[i];
                    if (iid.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
                    {
                        string file = Path.GetFileName(iid);
                        bundleIdxToHash[i] = file.Substring(0, file.Length - ".bundle".Length);
                    }
                }

                byte[] keyBytes = Convert.FromBase64String(root.GetProperty("m_KeyDataString").GetString() ?? "");
                byte[] bucketBytes = Convert.FromBase64String(root.GetProperty("m_BucketDataString").GetString() ?? "");
                byte[] entryBytes = Convert.FromBase64String(root.GetProperty("m_EntryDataString").GetString() ?? "");

                int numEntries = BitConverter.ToInt32(entryBytes, 0);
                var entryIid = new int[numEntries];
                var entryDep = new int[numEntries];
                for (int i = 0; i < numEntries; i++)
                {
                    int off = 4 + i * 28;
                    entryIid[i] = BitConverter.ToInt32(entryBytes, off);
                    entryDep[i] = BitConverter.ToInt32(entryBytes, off + 8);
                }

                int numBuckets = BitConverter.ToInt32(bucketBytes, 0);
                var bucketKeys = new string[numBuckets];
                var bucketEntries = new int[numBuckets][];
                int boff = 4;
                for (int i = 0; i < numBuckets; i++)
                {
                    int koff = BitConverter.ToInt32(bucketBytes, boff);
                    int ecount = BitConverter.ToInt32(bucketBytes, boff + 4);
                    boff += 8;
                    var eidxs = new int[ecount];
                    for (int j = 0; j < ecount; j++)
                    {
                        eidxs[j] = BitConverter.ToInt32(bucketBytes, boff);
                        boff += 4;
                    }
                    bucketEntries[i] = eidxs;
                    bucketKeys[i] = ReadStringKey(keyBytes, koff);
                }

                var charIconsById = new Dictionary<int, (string Key, string Name)>();
                var charIconsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var dressIconsById = new Dictionary<int, string>();
                var recallIconsById = new Dictionary<int, string>();
                var mainIconsById = new Dictionary<int, string>();
                var buildingIconsById = new Dictionary<int, string>();

                var folderCharaTag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var folderHasSpine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var folderHasCg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var scriptBuckets = new List<(string key, int[] eidxs, int bucketIdx)>();

                var voiceNameRegex = new Regex(@"^[\da-z]+_([a-z][a-z0-9_]*?)_\d+\.ogg$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
                var animeNameRegex = new Regex(@"^\d+_([a-z][a-z0-9_]*?)_\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

                for (int i = 0; i < numBuckets; i++)
                {
                    string key = bucketKeys[i];
                    if (string.IsNullOrEmpty(key)) continue;

                    if (key.StartsWith(CharaIconPrefix, StringComparison.Ordinal) && key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        string fn = key.Substring(CharaIconPrefix.Length);
                        fn = fn.Substring(0, fn.Length - 4);
                        int us = fn.IndexOf('_');
                        if (us > 0 && int.TryParse(fn.Substring(0, us), out int cid))
                        {
                            string cname = fn.Substring(us + 1);
                            charIconsById[cid] = (key, cname);
                            if (!charIconsByName.ContainsKey(cname))
                                charIconsByName[cname] = key;
                            int subUs = cname.IndexOf('_');
                            if (subUs > 0)
                            {
                                string baseName = cname.Substring(0, subUs);
                                if (!charIconsByName.ContainsKey(baseName))
                                    charIconsByName[baseName] = key;
                            }
                        }
                        continue;
                    }
                    if (key.StartsWith(DressIconPrefix, StringComparison.Ordinal) && key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        string numStr = key.Substring(DressIconPrefix.Length);
                        numStr = numStr.Substring(0, numStr.Length - 4);
                        if (int.TryParse(numStr, out int did))
                            dressIconsById[did] = key;
                        continue;
                    }
                    if (key.StartsWith(RecallIconPrefix, StringComparison.Ordinal) && key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        string numStr = key.Substring(RecallIconPrefix.Length);
                        numStr = numStr.Substring(0, numStr.Length - 4);
                        if (int.TryParse(numStr, out int rid))
                            recallIconsById[rid] = key;
                        continue;
                    }
                    if (key.StartsWith(MainIconPrefix, StringComparison.Ordinal) && key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        string numStr = key.Substring(MainIconPrefix.Length);
                        numStr = numStr.Substring(0, numStr.Length - 4);
                        if (int.TryParse(numStr, out int mid))
                            mainIconsById[mid] = key;
                        continue;
                    }
                    if (key.StartsWith(BuildingIconPrefix, StringComparison.Ordinal) && key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        string numStr = key.Substring(BuildingIconPrefix.Length);
                        numStr = numStr.Substring(0, numStr.Length - 4);
                        if (int.TryParse(numStr, out int bid))
                            buildingIconsById[bid] = key;
                        continue;
                    }

                    if (!key.StartsWith(AdvPrefix, StringComparison.Ordinal))
                        continue;

                    string rel = key.Substring(AdvPrefix.Length);
                    if (rel.EndsWith("/script.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        scriptBuckets.Add((key, bucketEntries[i], i));
                        continue;
                    }

                    var parts = rel.Split('/');
                    if (parts.Length < 3) continue;

                    string folderKey = parts[0] == "03_chara"
                        ? $"{parts[0]}/{parts[1]}"
                        : (parts.Length >= 4 ? $"{parts[0]}/{parts[1]}/{parts[2]}" : $"{parts[0]}/{parts[1]}");

                    if (rel.Contains("/anime/", StringComparison.OrdinalIgnoreCase))
                    {
                        folderHasSpine.Add(folderKey);
                        if (!folderCharaTag.ContainsKey(folderKey))
                        {
                            int animeIdx = Array.IndexOf(parts, "anime");
                            if (animeIdx >= 0 && animeIdx + 1 < parts.Length)
                            {
                                var m = animeNameRegex.Match(parts[animeIdx + 1]);
                                if (m.Success)
                                    folderCharaTag[folderKey] = m.Groups[1].Value;
                            }
                        }
                    }
                    else if (rel.Contains("/cg/", StringComparison.OrdinalIgnoreCase))
                    {
                        folderHasCg.Add(folderKey);
                    }
                    else if (rel.Contains("/voice/", StringComparison.OrdinalIgnoreCase) && !folderCharaTag.ContainsKey(folderKey))
                    {
                        string fname = parts[parts.Length - 1];
                        string cleaned = fname;
                        if (parts[0] == "03_chara" && cleaned.StartsWith(parts[1] + "_", StringComparison.OrdinalIgnoreCase))
                            cleaned = cleaned.Substring(parts[1].Length + 1);
                        var m = Regex.Match(cleaned, @"^([a-z][a-z0-9_]*?)_\d+\.ogg$", RegexOptions.IgnoreCase);
                        if (m.Success)
                            folderCharaTag[folderKey] = m.Groups[1].Value;
                        else
                        {
                            var m2 = voiceNameRegex.Match(fname);
                            if (m2.Success)
                                folderCharaTag[folderKey] = m2.Groups[1].Value;
                        }
                    }
                }

                // Propagate discovered character tags across all episodes sharing the same 03_chara ID
                var charaIdToTag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in folderCharaTag)
                {
                    if (kv.Key.StartsWith("03_chara/", StringComparison.OrdinalIgnoreCase))
                    {
                        string sub = kv.Key.Substring("03_chara/".Length);
                        int us = sub.IndexOf('_');
                        string cid = us > 0 ? sub.Substring(0, us) : sub;
                        if (!charaIdToTag.ContainsKey(cid) && !string.IsNullOrEmpty(kv.Value))
                            charaIdToTag[cid] = kv.Value;
                    }
                }

                foreach (var (key, eidxs, bucketIdx) in scriptBuckets)
                {
                    string rel = key.Substring(AdvPrefix.Length);
                    string folder = rel.Substring(0, rel.Length - "/script.txt".Length);
                    var parts = folder.Split('/');
                    string top = parts[0];

                    var cat = top switch
                    {
                        "03_chara" => SceneCategory.Chara,
                        "01_main" => SceneCategory.Main,
                        "02_event" => SceneCategory.Event,
                        "04_interaction" => SceneCategory.Interaction,
                        "05_tsuioku" => SceneCategory.Tsuioku,
                        "06_promotion" => SceneCategory.Promotion,
                        _ => SceneCategory.Other
                    };

                    bool isCached = false;
                    foreach (int ei in eidxs)
                    {
                        if (ei < 0 || ei >= numEntries) continue;
                        int depIdx = entryDep[ei];
                        if (depIdx >= 0 && depIdx < numBuckets)
                        {
                            foreach (int dei in bucketEntries[depIdx])
                            {
                                if (dei < 0 || dei >= numEntries) continue;
                                if (bundleIdxToHash.TryGetValue(entryIid[dei], out string bhash) && cachedHashes.Contains(bhash))
                                {
                                    isCached = true;
                                    break;
                                }
                            }
                        }
                        if (isCached) break;
                    }

                    folderCharaTag.TryGetValue(folder, out string charaTag);
                    bool hasSpine = folderHasSpine.Contains(folder);
                    bool hasCg = folderHasCg.Contains(folder);
                    bool isAdult = folder.EndsWith("_03h", StringComparison.OrdinalIgnoreCase)
                                || folder.Contains("_h", StringComparison.OrdinalIgnoreCase);

                    string thumbKey = null;
                    long primaryNum = 0;
                    long secondaryNum = 0;
                    string baseTitle = null;

                    if (cat == SceneCategory.Chara && parts.Length >= 2)
                    {
                        string sub = parts[1];
                        var subParts = sub.Split('_');
                        if (string.IsNullOrEmpty(charaTag) && charaIdToTag.TryGetValue(subParts[0], out string sharedTag))
                            charaTag = sharedTag;
                        if (int.TryParse(subParts[0], out int cid))
                        {
                            primaryNum = cid;
                            if (subParts.Length > 1)
                                secondaryNum = ExtractLeadingInt(subParts[1]);

                            if (cid < 1000)
                            {
                                if (charIconsById.TryGetValue(cid + 1000, out var info))
                                {
                                    thumbKey = info.Key;
                                    if (!string.IsNullOrEmpty(info.Name))
                                        charaTag = info.Name;
                                }
                            }
                            else if (cid < 10000)
                            {
                                if (cid < 2000)
                                    cat = SceneCategory.Seasonal;

                                if (charIconsById.TryGetValue(cid + 10000, out var info))
                                {
                                    thumbKey = info.Key;
                                    if (!string.IsNullOrEmpty(info.Name))
                                        charaTag = info.Name;
                                }
                            }
                            else
                            {
                                cat = SceneCategory.Dress;
                                if (dressIconsById.TryGetValue(cid, out string dKey))
                                    thumbKey = dKey;
                            }

                            string prettyChara = !string.IsNullOrEmpty(charaTag)
                                ? FormatCharaName(charaTag)
                                : (cat == SceneCategory.Dress ? $"Dress #{cid}" : $"Chara #{cid}");
                            string epStr = secondaryNum > 0 ? $"Ep. {secondaryNum}" : (subParts.Length > 1 ? subParts[1] : "");
                            baseTitle = string.IsNullOrEmpty(epStr) ? prettyChara : $"{prettyChara} - {epStr}";
                        }
                    }
                    else if (cat == SceneCategory.Main && parts.Length >= 2)
                    {
                        primaryNum = ExtractLeadingInt(parts[1]);
                        if (parts.Length >= 3)
                            secondaryNum = ExtractCompositeInt(parts[2]);

                        int mapped = primaryNum >= 200 ? (int)(primaryNum - 190) : (int)(primaryNum - 100);
                        if (mainIconsById.TryGetValue(mapped, out string mKey))
                            thumbKey = mKey;
                        else if (mainIconsById.TryGetValue((int)primaryNum, out string mKey2))
                            thumbKey = mKey2;

                        baseTitle = FormatMainTitle(parts);
                    }
                    else if (cat == SceneCategory.Event)
                    {
                        if (parts.Length >= 3)
                            primaryNum = ExtractLeadingInt(parts[2]);
                        if (parts.Length >= 4)
                            secondaryNum = ExtractCompositeInt(parts[3]);
                        baseTitle = FormatEventTitle(parts);
                    }
                    else if (cat == SceneCategory.Tsuioku && parts.Length >= 2)
                    {
                        primaryNum = ExtractLeadingInt(parts[1]);
                        if (parts.Length >= 3)
                            secondaryNum = ExtractCompositeInt(parts[2]);
                        if (recallIconsById.TryGetValue((int)primaryNum, out string rKey))
                            thumbKey = rKey;
                        string ep = parts.Length >= 3 ? FormatEpisodeCode(parts[2]) : "";
                        baseTitle = string.IsNullOrEmpty(ep) ? $"Recollection #{primaryNum}" : $"Recollection #{primaryNum} - {ep}";
                    }
                    else if (cat == SceneCategory.Interaction && parts.Length >= 2)
                    {
                        primaryNum = ExtractLeadingInt(parts[1]);
                        if (parts.Length >= 3)
                            secondaryNum = ExtractCompositeInt(parts[2]);
                        if (buildingIconsById.TryGetValue((int)primaryNum, out string bKey))
                            thumbKey = bKey;
                        string ep = parts.Length >= 3 ? FormatEpisodeCode(parts[2]) : "";
                        baseTitle = string.IsNullOrEmpty(ep) ? $"Interaction #{primaryNum}" : $"Interaction #{primaryNum} - {ep}";
                    }
                    else if (cat == SceneCategory.Promotion)
                    {
                        if (parts.Length >= 2) primaryNum = ExtractLeadingInt(parts[1]);
                        if (parts.Length >= 3) secondaryNum = ExtractCompositeInt(parts[2]);
                        baseTitle = $"Promo - {string.Join(" / ", parts.Skip(1))}";
                    }
                    else
                    {
                        if (parts.Length >= 2) primaryNum = ExtractLeadingInt(parts[1]);
                        if (parts.Length >= 3) secondaryNum = ExtractCompositeInt(parts[2]);
                        baseTitle = string.Join(" / ", parts);
                    }

                    if (thumbKey == null && cat != SceneCategory.Chara && cat != SceneCategory.Seasonal && cat != SceneCategory.Dress && !string.IsNullOrEmpty(charaTag))
                    {
                        if (charIconsByName.TryGetValue(charaTag, out string byName))
                            thumbKey = byName;
                        else
                        {
                            int us = charaTag.IndexOf('_');
                            if (us > 0 && charIconsByName.TryGetValue(charaTag.Substring(0, us), out string byBase))
                                thumbKey = byBase;
                        }
                    }

                    string jpTitle = "";
                    if (jpTitles != null && jpTitles.TryGetValue(folder, out string foundJp))
                        jpTitle = foundJp;

                    var entry = new StoryEntry
                    {
                        FullKey = key,
                        RelativePath = rel,
                        FolderPath = folder,
                        BaseTitle = baseTitle ?? folder,
                        JpTitle = jpTitle,
                        CharaTag = charaTag ?? "",
                        ThumbnailKey = thumbKey,
                        Category = cat,
                        IsAdult = isAdult,
                        HasSpine = hasSpine,
                        HasCg = hasCg,
                        IsCached = isCached,
                        PrimaryNum = primaryNum,
                        SecondaryNum = secondaryNum,
                        CatalogIndex = bucketIdx
                    };
                    entry.RebuildDisplayName();
                    results.Add(entry);
                }

                statusMsg = $"Loaded {results.Count} scenes from {Path.GetFileName(catalogPath)}";
                return results;
            }
            catch (Exception ex)
            {
                statusMsg = $"Catalog error: {ex.Message}";
                return results;
            }
        }

        private static string FormatCharaName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var parts = raw.Split('_');
            string main = Capitalize(parts[0]);
            if (parts.Length == 1) return main;

            var rest = new List<string>();
            for (int i = 1; i < parts.Length; i++)
            {
                if (VariantPrettyNames.TryGetValue(parts[i], out string pretty))
                    rest.Add(pretty);
                else
                    rest.Add(Capitalize(parts[i]));
            }
            return $"{main} ({string.Join(" ", rest)})";
        }

        private static string FormatMainTitle(string[] parts)
        {
            // e.g. 01_main / 101 / 01_0   or   01_main / 210 / 20_05b_5
            long chCode = ExtractLeadingInt(parts[1]);
            string chLabel;
            if (chCode >= 100 && chCode < 200)
                chLabel = $"Part 1 Ch.{chCode - 100}";
            else if (chCode >= 200 && chCode < 300)
                chLabel = $"Part 2 Ch.{chCode - 200}";
            else if (chCode >= 300 && chCode < 400)
                chLabel = $"Part 3 Ch.{chCode - 300}";
            else
                chLabel = $"Main Ch.{chCode}";

            if (parts.Length < 3) return chLabel;
            return $"{chLabel} - {FormatEpisodeCode(parts[2])}";
        }

        private static string FormatEventTitle(string[] parts)
        {
            // e.g. 02_event / 01_story / 025 / 08_0
            if (parts.Length < 3) return string.Join(" / ", parts);
            string subType = parts[1] switch
            {
                "01_story" => "Story Event",
                "02_multi" => "Multi Event",
                "03_limit" => "Limit Event",
                _ => $"Event ({parts[1]})"
            };
            long evId = ExtractLeadingInt(parts[2]);
            string prefix = $"{subType} #{evId}";
            if (parts.Length < 4) return prefix;
            return $"{prefix} - {FormatEpisodeCode(parts[3])}";
        }

        private static string FormatEpisodeCode(string epCode)
        {
            // Patterns:
            //   "20_05b_5" -> "Ep. 5B (Post)"
            //   "18_05_0"  -> "Ep. 5"
            //   "05_0"     -> "Ep. 5"
            //   "05_5"     -> "Ep. 5 (Post)"
            var segs = epCode.Split('_');
            if (segs.Length == 3)
            {
                string epPart = TrimLeadingZeros(segs[1]).ToUpperInvariant();
                string timing = segs[2] == "5" ? " (Post)" : (segs[2] == "0" ? "" : $" ({segs[2]})");
                return $"Ep. {epPart}{timing}";
            }
            if (segs.Length == 2)
            {
                string epPart = TrimLeadingZeros(segs[0]).ToUpperInvariant();
                string timing = segs[1] == "5" ? " (Post)" : (segs[1] == "0" ? "" : $" ({segs[1]})");
                return $"Ep. {epPart}{timing}";
            }
            return $"Ep. {TrimLeadingZeros(epCode)}";
        }

        private static string TrimLeadingZeros(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            int i = 0;
            while (i < s.Length - 1 && s[i] == '0' && char.IsDigit(s[i + 1])) i++;
            return s.Substring(i);
        }

        private static string Capitalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return char.ToUpper(s[0], CultureInfo.InvariantCulture) + s.Substring(1);
        }

        private static long ExtractLeadingInt(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            long val = 0;
            bool any = false;
            foreach (char c in s)
            {
                if (c >= '0' && c <= '9')
                {
                    val = val * 10 + (c - '0');
                    any = true;
                }
                else if (any) break;
            }
            return val;
        }

        private static long ExtractCompositeInt(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            var matches = Regex.Matches(s, @"\d+");
            long val = 0;
            for (int i = 0; i < matches.Count && i < 3; i++)
            {
                if (long.TryParse(matches[i].Value, out long n))
                    val = val * 1000 + Math.Min(999, n);
            }
            return val;
        }

        private static string ReadStringKey(byte[] buf, int off)
        {
            if (off < 0 || off >= buf.Length) return null;
            byte ktype = buf[off++];
            if (ktype == 0)
            {
                int len = BitConverter.ToInt32(buf, off);
                off += 4;
                return Encoding.ASCII.GetString(buf, off, len);
            }
            if (ktype == 1)
            {
                int len = BitConverter.ToInt32(buf, off);
                off += 4;
                return Encoding.Unicode.GetString(buf, off, len);
            }
            return null;
        }
    }
}
