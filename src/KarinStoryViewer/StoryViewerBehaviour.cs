using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BepInEx;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using ThinkAndFeel.Scone;
using ThinkAndFeel.Scone.Adventure;
using ThinkAndFeel.Scone.AdventurePlayer;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.EventSystems;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace KarinStoryViewer
{
    public class StoryViewerBehaviour : MonoBehaviour
    {
        public static StoryViewerBehaviour Instance { get; private set; }
        public static bool IsPlayingFromViewer { get; set; }
        public static bool IsUsingDirectAdventureLoad { get; set; }
        public static bool SuppressFatalErrors { get; set; } = true;
        public static bool IsOverlayOpen => Instance != null && (Instance._showWindow || Instance._showSettings);

        public StoryViewerBehaviour(IntPtr ptr) : base(ptr) { }

        private bool _showWindow = false;
        private bool _showSettings = false;
        private bool _initializedCatalog = false;
        private bool _autoTestTriggered = false;
        private string _pendingScenePath = null;
        private string _currentPlayingFolder = null;
        private string _statusMessage = "Press F9 or click [StoryViewer] to open";
        private string _nowPlaying = "";

        // Audio & Textbox settings (persisted to KarinStoryViewer_Settings.json)
        private float _bgmVolume = 0.8f;
        private float _seVolume = 0.8f;
        private float _voiceVolume = 1.0f;
        private float _textboxOpacity = 1.0f;
        private bool _settingsDirty = false;
        private float _lastOpacityApplyTime = 0f;

        private string SettingsFilePath => Path.Combine(Paths.ConfigPath, "KarinStoryViewer_Settings.json");

        private List<StoryEntry> _allEntries = new();
        private List<StoryEntry> _filtered = new();

        // Persistent Japanese title cache + reading history
        private Dictionary<string, string> _jpTitles = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _readFolders = new(StringComparer.OrdinalIgnoreCase);
        private string _lastReadFolder = "";
        private string _lastReadMainFolder = "";

        private string TitlesFilePath => Path.Combine(Paths.ConfigPath, "KarinStoryViewer_Titles.json");
        private string HistoryFilePath => Path.Combine(Paths.ConfigPath, "KarinStoryViewer_History.json");

        private SceneCategory _selectedCategory = SceneCategory.Seasonal;
        private SortMode _sortMode = SortMode.Newest;
        private string _searchQuery = "";
        private string _lastSearchQuery = "";
        private bool _onlyAdult = false;
        private bool _onlySpine = false;
        private bool _onlyCached = false;

        private int _pathMode = 0;

        private readonly Dictionary<string, Texture2D> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _thumbFailed = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Key, AsyncOperationHandle<Texture2D> Handle)> _thumbLoading = new();
        private readonly HashSet<string> _thumbLoadingKeys = new(StringComparer.OrdinalIgnoreCase);
        private const int MaxConcurrentThumbLoads = 8;

        private float _scrollY = 0f;
        private int _lastScreenW = 0;
        private int _lastScreenH = 0;
        private Rect _panelRect = new Rect(20, 20, 820, 560);

        private bool _stylesReady = false;
        private Font _jpFont;
        private Texture2D _texBg;
        private Texture2D _texHeader;
        private Texture2D _texRowEven;
        private Texture2D _texRowOdd;
        private Texture2D _texBorder;
        private Texture2D _texThumbPlaceholder;
        private Texture2D _texLastReadBg;
        private GUIStyle _titleStyle;
        private GUIStyle _statusStyle;
        private GUIStyle _rowLabelStyle;
        private GUIStyle _subLabelStyle;
        private GUIStyle _tagCachedStyle;
        private GUIStyle _tagCdnStyle;
        private GUIStyle _tagReadStyle;

        private static readonly (string Label, SceneCategory Cat)[] Tabs = new[]
        {
            ("Seasonal", SceneCategory.Seasonal),
            ("Chara", SceneCategory.Chara),
            ("Dress", SceneCategory.Dress),
            ("Main", SceneCategory.Main),
            ("Event", SceneCategory.Event),
            ("Interact", SceneCategory.Interaction),
            ("Tsuioku", SceneCategory.Tsuioku),
            ("All", SceneCategory.All),
        };

        private static readonly (string Label, SortMode Mode)[] SortModes = new[]
        {
            ("Newest", SortMode.Newest),
            ("Name", SortMode.Name),
            ("Oldest", SortMode.Oldest),
        };

        private void Awake()
        {
            Instance = this;
            Plugin.Log.LogInfo("StoryViewerBehaviour Awake()");
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F9))
            {
                ToggleWindow();
            }
            if (Input.GetKeyDown(KeyCode.F10))
            {
                ToggleSettingsPopup();
            }

            if (!_initializedCatalog && Time.frameCount > 30)
            {
                LoadCatalog();
            }

            if (IsPlayingFromViewer && Time.unscaledTime - _lastOpacityApplyTime > 0.15f)
            {
                _lastOpacityApplyTime = Time.unscaledTime;
                ApplyTextboxOpacity();
            }

            PollThumbnails();

            if (!string.IsNullOrEmpty(_pendingScenePath))
            {
                var advCtrl2 = UnityEngine.Object.FindObjectOfType<AdventureController2>();
                if (advCtrl2 != null && advCtrl2.gameObject.activeInHierarchy)
                {
                    string path = _pendingScenePath;
                    _pendingScenePath = null;
                    Plugin.Log.LogInfo($"[StoryViewer] Adventure.unity ready! Calling AdventureController2.Initialize(true) + Play('{path}')");
                    try
                    {
                        EnsureAdventureUiInteractive();
                        ApplyAudioVolumes();
                        advCtrl2.Initialize(true);
                        Action onEnd = () =>
                        {
                            Plugin.Log.LogInfo("[StoryViewer] AdventureController2 playback finished.");
                            OnViewerSceneEnded();
                        };
                        advCtrl2.Play(path, onEnd, true);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogError($"[StoryViewer] Error starting pending scene: {ex}");
                        _statusMessage = $"Error: {ex.Message}";
                        IsPlayingFromViewer = false;
                        _showWindow = true;
                    }
                }
            }

            if (_initializedCatalog && !_autoTestTriggered && Time.frameCount > 90)
            {
                string testScene = Environment.GetEnvironmentVariable("KARIN_TEST_PLAY");
                if (!string.IsNullOrEmpty(testScene))
                {
                    _autoTestTriggered = true;
                    string modeEnv = Environment.GetEnvironmentVariable("KARIN_TEST_PATHMODE");
                    if (int.TryParse(modeEnv, out int pm)) _pathMode = pm;
                    var match = _allEntries.Find(e =>
                        e.FolderPath.Equals(testScene, StringComparison.OrdinalIgnoreCase) ||
                        e.FullKey.Equals(testScene, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        Plugin.Log.LogInfo($"[AutoTest] Triggering PlayStory for {match.DisplayName} (pathMode={_pathMode})");
                        PlayStory(match);
                    }
                }
            }
        }

        [HideFromIl2Cpp]
        public void CaptureTitleFromScript(string scriptText)
        {
            if (string.IsNullOrEmpty(scriptText) || string.IsNullOrEmpty(_currentPlayingFolder))
                return;

            string extracted = ExtractTitleFromScriptText(scriptText);
            if (string.IsNullOrEmpty(extracted))
                return;

            if (!_jpTitles.TryGetValue(_currentPlayingFolder, out string existing) || existing != extracted)
            {
                _jpTitles[_currentPlayingFolder] = extracted;
                SaveTitlesFile();

                var entry = _allEntries.Find(e => e.FolderPath.Equals(_currentPlayingFolder, StringComparison.OrdinalIgnoreCase));
                if (entry != null)
                {
                    entry.JpTitle = extracted;
                    entry.RebuildDisplayName();
                }
                Plugin.Log.LogInfo($"[StoryViewer] Captured title for '{_currentPlayingFolder}': {extracted}");
            }
        }

        [HideFromIl2Cpp]
        private static string ExtractTitleFromScriptText(string text)
        {
            string eventTitle = null;
            string sceneTitle = null;
            string headerLine = null;

            using var reader = new StringReader(text);
            for (int i = 0; i < 30; i++)
            {
                string line = reader.ReadLine();
                if (line == null) break;
                string t = line.Trim();
                if (t.StartsWith("[")) break;

                // //イベントタイトル「...」
                var mEv = Regex.Match(t, @"イベントタイトル[「：:\s　]*(.+?)[」\s　]*$");
                if (mEv.Success)
                {
                    string val = mEv.Groups[1].Value.Trim('「', '」', ' ', '\u3000', '★', '☆');
                    if (val.Length > 0) eventTitle = val;
                    continue;
                }

                // //タイトル「...」 or //タイトル　... or タイトル：...
                var mTi = Regex.Match(t, @"タイトル[「：:\s　]+(.+?)[」\s　]*$");
                if (mTi.Success)
                {
                    string val = mTi.Groups[1].Value.Trim('「', '」', ' ', '\u3000', '★', '☆');
                    if (val.Length > 0 && val != "仮") sceneTitle = val;
                    continue;
                }

                // //魔王カリンちゃんＲＰＧ　第２部　１０章　５話（後）
                if (headerLine == null && (t.Contains("第") && t.Contains("章") && t.Contains("話")))
                {
                    headerLine = t.TrimStart('/', '*', ' ', '\u3000')
                        .Replace("魔王カリンちゃんＲＰＧ", "")
                        .Replace("魔王カリンちゃんRPG", "")
                        .Replace("カリンちゃんＲＰＧ", "")
                        .Trim(' ', '\u3000');
                }
            }

            if (!string.IsNullOrEmpty(eventTitle) && !string.IsNullOrEmpty(sceneTitle))
                return $"{eventTitle} / {sceneTitle}";
            if (!string.IsNullOrEmpty(sceneTitle))
                return sceneTitle;
            if (!string.IsNullOrEmpty(eventTitle))
                return eventTitle;
            return headerLine;
        }

        [HideFromIl2Cpp]
        private void LoadPersistence()
        {
            // Load JP titles cache
            try
            {
                if (File.Exists(TitlesFilePath))
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(TitlesFilePath, Encoding.UTF8));
                    if (dict != null)
                        _jpTitles = new Dictionary<string, string>(dict, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[StoryViewer] Could not load titles cache: {ex.Message}");
            }

            // Load reading history
            try
            {
                if (File.Exists(HistoryFilePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(HistoryFilePath, Encoding.UTF8));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("lastRead", out var lr)) _lastReadFolder = lr.GetString() ?? "";
                    if (root.TryGetProperty("lastReadMain", out var lrm)) _lastReadMainFolder = lrm.GetString() ?? "";
                    if (root.TryGetProperty("read", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        _readFolders.Clear();
                        foreach (var el in arr.EnumerateArray())
                        {
                            string v = el.GetString();
                            if (!string.IsNullOrEmpty(v)) _readFolders.Add(v);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[StoryViewer] Could not load history: {ex.Message}");
            }

            // Load Audio & Textbox settings
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFilePath, Encoding.UTF8));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("bgm", out var b)) _bgmVolume = Mathf.Clamp01(b.GetSingle());
                    if (root.TryGetProperty("se", out var s)) _seVolume = Mathf.Clamp01(s.GetSingle());
                    if (root.TryGetProperty("voice", out var v)) _voiceVolume = Mathf.Clamp01(v.GetSingle());
                    if (root.TryGetProperty("textboxOpacity", out var o)) _textboxOpacity = Mathf.Clamp01(o.GetSingle());
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[StoryViewer] Could not load settings: {ex.Message}");
            }
            ApplyAudioVolumes();
        }

        [HideFromIl2Cpp]
        private void SaveSettingsFile()
        {
            try
            {
                Directory.CreateDirectory(Paths.ConfigPath);
                var payload = new
                {
                    bgm = Math.Round(_bgmVolume, 3),
                    se = Math.Round(_seVolume, 3),
                    voice = Math.Round(_voiceVolume, 3),
                    textboxOpacity = Math.Round(_textboxOpacity, 3)
                };
                var opts = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(payload, opts), Encoding.UTF8);
                _settingsDirty = false;
            }
            catch { }
        }

        public void ToggleSettingsPopup()
        {
            _showSettings = !_showSettings;
            if (!_showSettings && _settingsDirty)
                SaveSettingsFile();
            SyncAdventurePause();
        }

        [HideFromIl2Cpp]
        private void SyncAdventurePause()
        {
            try
            {
                if (IsPlayingFromViewer)
                    AdventureUtil.SetPause(_showWindow || _showSettings);
            }
            catch { }
        }

        [HideFromIl2Cpp]
        private void ApplyAudioVolumes()
        {
            try
            {
                OptionValue.IsNoSave = true;
                OptionValue.Bgm = _bgmVolume;
                OptionValue.Se = _seVolume;
                OptionValue.Voice = _voiceVolume;

                var snd = Sound.Instance;
                if (snd != null && snd._manager != null)
                {
                    snd._manager.Bgm?.SetVolume(_bgmVolume);
                    snd._manager.Se?.SetVolume(_seVolume);
                    snd._manager.Bgs?.SetVolume(_seVolume);
                    snd._manager.Voice?.SetVolume(_voiceVolume);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[StoryViewer] ApplyAudioVolumes warning: {ex.Message}");
            }
        }

        [HideFromIl2Cpp]
        private void ApplyTextboxOpacity()
        {
            try
            {
                var tw = UnityEngine.Object.FindObjectOfType<TextWindowComponent>();
                if (tw == null) return;

                var images = tw.GetComponentsInChildren<Image>(true);
                if (images == null) return;

                Transform iconSendTr = tw._iconSend != null ? tw._iconSend.transform : null;
                Transform imgRootTr = tw._imageRoot != null ? tw._imageRoot.transform : null;

                foreach (var img in images)
                {
                    if (img == null) continue;
                    // Skip next-page icon and character face portrait
                    if (iconSendTr != null && (img.transform == iconSendTr || img.transform.IsChildOf(iconSendTr)))
                        continue;
                    if (imgRootTr != null && (img.transform == imgRootTr || img.transform.IsChildOf(imgRootTr)))
                        continue;

                    var col = img.color;
                    if (Mathf.Abs(col.a - _textboxOpacity) > 0.005f)
                    {
                        col.a = _textboxOpacity;
                        img.color = col;
                    }
                }
            }
            catch { }
        }

        [HideFromIl2Cpp]
        private void SaveTitlesFile()
        {
            try
            {
                Directory.CreateDirectory(Paths.ConfigPath);
                var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                File.WriteAllText(TitlesFilePath, JsonSerializer.Serialize(_jpTitles, opts), Encoding.UTF8);
            }
            catch { }
        }

        [HideFromIl2Cpp]
        private void SaveHistoryFile()
        {
            try
            {
                Directory.CreateDirectory(Paths.ConfigPath);
                var payload = new
                {
                    lastRead = _lastReadFolder,
                    lastReadMain = _lastReadMainFolder,
                    read = new List<string>(_readFolders)
                };
                var opts = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(HistoryFilePath, JsonSerializer.Serialize(payload, opts), Encoding.UTF8);
            }
            catch { }
        }

        [HideFromIl2Cpp]
        private void PollThumbnails()
        {
            if (_thumbLoading.Count == 0) return;

            for (int i = _thumbLoading.Count - 1; i >= 0; i--)
            {
                var (key, handle) = _thumbLoading[i];
                if (!handle.IsValid())
                {
                    _thumbLoading.RemoveAt(i);
                    _thumbLoadingKeys.Remove(key);
                    _thumbFailed.Add(key);
                    continue;
                }
                if (handle.IsDone)
                {
                    _thumbLoading.RemoveAt(i);
                    _thumbLoadingKeys.Remove(key);
                    if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
                        _thumbCache[key] = handle.Result;
                    else
                        _thumbFailed.Add(key);
                }
            }
        }

        [HideFromIl2Cpp]
        private Texture2D GetOrRequestThumbnail(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (_thumbCache.TryGetValue(key, out var tex)) return tex;
            if (_thumbFailed.Contains(key) || _thumbLoadingKeys.Contains(key)) return null;
            if (_thumbLoading.Count >= MaxConcurrentThumbLoads) return null;

            try
            {
                var handle = Addressables.LoadAssetAsync<Texture2D>(key);
                _thumbLoading.Add((key, handle));
                _thumbLoadingKeys.Add(key);
            }
            catch
            {
                _thumbFailed.Add(key);
            }
            return null;
        }

        public void ToggleWindow()
        {
            if (!_initializedCatalog)
                LoadCatalog();

            _showWindow = !_showWindow;
            if (_showWindow)
                FitPanelToScreen();
            SyncAdventurePause();
        }

        public void OnViewerSceneEnded()
        {
            IsPlayingFromViewer = false;
            _nowPlaying = "";
            _statusMessage = "Scene finished. Select another scene to play.";
            _showWindow = true;
            FitPanelToScreen();
        }

        [HideFromIl2Cpp]
        private void LoadCatalog()
        {
            _initializedCatalog = true;
            LoadPersistence();
            _allEntries = CatalogIndexer.LoadFromLocalCatalog(_jpTitles, out string msg);
            _statusMessage = $"{msg} ({_jpTitles.Count} JP titles cached)";
            Plugin.Log.LogInfo($"[Catalog] {_statusMessage}");
            RebuildFilter();
        }

        [HideFromIl2Cpp]
        private void FitPanelToScreen()
        {
            _lastScreenW = Screen.width;
            _lastScreenH = Screen.height;
            float w = Mathf.Min(Mathf.Max(560f, Screen.width - 36f), 940f);
            float h = Mathf.Min(Mathf.Max(380f, Screen.height - 36f), 780f);
            _panelRect = new Rect(
                Mathf.Max(8f, (Screen.width - w) * 0.5f),
                Mathf.Max(8f, (Screen.height - h) * 0.5f),
                w,
                h
            );
        }

        [HideFromIl2Cpp]
        private void RebuildFilter()
        {
            string q = (_searchQuery ?? "").Trim().ToLowerInvariant();
            _filtered.Clear();

            foreach (var e in _allEntries)
            {
                if (_selectedCategory != SceneCategory.All && e.Category != _selectedCategory)
                    continue;
                if (_onlyAdult && !e.IsAdult)
                    continue;
                if (_onlySpine && !e.HasSpine)
                    continue;
                if (_onlyCached && !e.IsCached)
                    continue;
                if (q.Length > 0 && !e.SearchText.Contains(q, StringComparison.Ordinal))
                    continue;

                _filtered.Add(e);
            }

            ApplySort();
            _scrollY = 0f;
        }

        [HideFromIl2Cpp]
        private void ApplySort()
        {
            switch (_sortMode)
            {
                case SortMode.Newest:
                    _filtered.Sort((a, b) =>
                    {
                        int c = b.PrimaryNum.CompareTo(a.PrimaryNum);
                        if (c != 0) return c;
                        c = b.SecondaryNum.CompareTo(a.SecondaryNum);
                        if (c != 0) return c;
                        c = b.IsAdult.CompareTo(a.IsAdult);
                        if (c != 0) return c;
                        return string.Compare(b.FolderPath, a.FolderPath, StringComparison.OrdinalIgnoreCase);
                    });
                    break;

                case SortMode.Name:
                    _filtered.Sort((a, b) =>
                    {
                        int c = string.Compare(a.BaseTitle, b.BaseTitle, StringComparison.OrdinalIgnoreCase);
                        if (c != 0) return c;
                        return string.Compare(a.FolderPath, b.FolderPath, StringComparison.OrdinalIgnoreCase);
                    });
                    break;

                case SortMode.Oldest:
                default:
                    _filtered.Sort((a, b) =>
                    {
                        int c = a.PrimaryNum.CompareTo(b.PrimaryNum);
                        if (c != 0) return c;
                        c = a.SecondaryNum.CompareTo(b.SecondaryNum);
                        if (c != 0) return c;
                        return string.Compare(a.FolderPath, b.FolderPath, StringComparison.OrdinalIgnoreCase);
                    });
                    break;
            }
        }

        [HideFromIl2Cpp]
        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            try
            {
                var fontNames = new Il2CppStringArray(new[] { "Yu Gothic UI", "Meiryo UI", "Meiryo", "MS Gothic", "Arial" });
                _jpFont = Font.CreateDynamicFontFromOSFont(fontNames, 13);
            }
            catch { }

            _texBg = MakeTex(new Color(0.09f, 0.10f, 0.13f, 0.96f));
            _texHeader = MakeTex(new Color(0.14f, 0.16f, 0.22f, 0.98f));
            _texRowEven = MakeTex(new Color(0.13f, 0.14f, 0.18f, 0.94f));
            _texRowOdd = MakeTex(new Color(0.16f, 0.17f, 0.22f, 0.94f));
            _texBorder = MakeTex(new Color(0.32f, 0.45f, 0.68f, 0.90f));
            _texThumbPlaceholder = MakeTex(new Color(0.20f, 0.22f, 0.28f, 1.0f));
            _texLastReadBg = MakeTex(new Color(0.14f, 0.20f, 0.28f, 0.95f));

            _titleStyle = new GUIStyle(GUI.skin.label);
            _titleStyle.normal.textColor = Color.white;
            _titleStyle.fontSize = 15;
            _titleStyle.fontStyle = FontStyle.Bold;
            _titleStyle.alignment = TextAnchor.MiddleLeft;
            if (_jpFont != null) _titleStyle.font = _jpFont;

            _statusStyle = new GUIStyle(GUI.skin.label);
            _statusStyle.normal.textColor = new Color(0.80f, 0.85f, 0.95f);
            _statusStyle.fontSize = 12;
            _statusStyle.alignment = TextAnchor.MiddleLeft;
            if (_jpFont != null) _statusStyle.font = _jpFont;

            _rowLabelStyle = new GUIStyle(GUI.skin.label);
            _rowLabelStyle.normal.textColor = new Color(0.95f, 0.96f, 0.99f);
            _rowLabelStyle.fontSize = 13;
            _rowLabelStyle.fontStyle = FontStyle.Bold;
            _rowLabelStyle.alignment = TextAnchor.MiddleLeft;
            if (_jpFont != null) _rowLabelStyle.font = _jpFont;

            _subLabelStyle = new GUIStyle(GUI.skin.label);
            _subLabelStyle.normal.textColor = new Color(0.68f, 0.74f, 0.85f);
            _subLabelStyle.fontSize = 11;
            _subLabelStyle.alignment = TextAnchor.MiddleLeft;
            if (_jpFont != null) _subLabelStyle.font = _jpFont;

            _tagCachedStyle = new GUIStyle(GUI.skin.label);
            _tagCachedStyle.normal.textColor = new Color(0.45f, 0.95f, 0.55f);
            _tagCachedStyle.fontSize = 11;
            _tagCachedStyle.alignment = TextAnchor.MiddleCenter;

            _tagCdnStyle = new GUIStyle(GUI.skin.label);
            _tagCdnStyle.normal.textColor = new Color(0.55f, 0.80f, 1.0f);
            _tagCdnStyle.fontSize = 11;
            _tagCdnStyle.alignment = TextAnchor.MiddleCenter;

            _tagReadStyle = new GUIStyle(GUI.skin.label);
            _tagReadStyle.normal.textColor = new Color(1.0f, 0.85f, 0.40f);
            _tagReadStyle.fontSize = 11;
            _tagReadStyle.fontStyle = FontStyle.Bold;
            _tagReadStyle.alignment = TextAnchor.MiddleCenter;
        }

        [HideFromIl2Cpp]
        private static Texture2D MakeTex(Color col)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.SetPixel(0, 0, col);
            tex.Apply();
            return tex;
        }

        private void OnGUI()
        {
            EnsureStyles();
            GUI.depth = -1000;

            if (!_showWindow)
            {
                if (!IsPlayingFromViewer)
                {
                    if (GUI.Button(new Rect(10, 10, 145, 28), "StoryViewer (F9)"))
                        ToggleWindow();
                }
                if (_showSettings)
                    DrawSettingsPopup();
                return;
            }

            if (_lastScreenW != Screen.width || _lastScreenH != Screen.height || _panelRect.width < 100f)
                FitPanelToScreen();

            float x = _panelRect.x;
            float y = _panelRect.y;
            float w = _panelRect.width;
            float h = _panelRect.height;

            GUI.DrawTexture(new Rect(x - 1, y - 1, w + 2, h + 2), _texBorder);
            GUI.DrawTexture(new Rect(x, y, w, h), _texBg);

            // Header bar
            GUI.DrawTexture(new Rect(x, y, w, 34), _texHeader);
            GUI.Label(new Rect(x + 12, y + 3, w - 310, 28), "Karin RPG X - StoryViewer  [F9]", _titleStyle);

            if (GUI.Button(new Rect(x + w - 294, y + 5, 80, 24), "Settings"))
                ToggleSettingsPopup();
            if (GUI.Button(new Rect(x + w - 208, y + 5, 105, 24), "Reload Catalog"))
                LoadCatalog();
            if (GUI.Button(new Rect(x + w - 98, y + 5, 88, 24), "Close (F9)"))
            {
                _showWindow = false;
                SyncAdventurePause();
                return;
            }

            float cy = y + 38;
            float pad = 10f;

            // Status / Now Playing OR Last Read resume bar
            if (!string.IsNullOrEmpty(_nowPlaying))
            {
                GUI.Label(new Rect(x + 12, cy, w - 175, 22), $"Playing: {_nowPlaying}", _tagCachedStyle);
                if (GUI.Button(new Rect(x + w - 155, cy, 145, 22), "Stop Current Scene"))
                    StopCurrentScene();
                cy += 26;
            }
            else
            {
                GUI.Label(new Rect(x + 12, cy, w - 24, 20), _statusMessage, _statusStyle);
                cy += 22;

                string resumeTarget = (_selectedCategory == SceneCategory.Main && !string.IsNullOrEmpty(_lastReadMainFolder))
                    ? _lastReadMainFolder
                    : _lastReadFolder;
                if (!string.IsNullOrEmpty(resumeTarget))
                {
                    var lastEntry = _allEntries.Find(e => e.FolderPath.Equals(resumeTarget, StringComparison.OrdinalIgnoreCase));
                    if (lastEntry != null)
                    {
                        GUI.DrawTexture(new Rect(x + pad, cy, w - pad * 2, 24), _texLastReadBg);
                        string lbl = _selectedCategory == SceneCategory.Main && resumeTarget == _lastReadMainFolder
                            ? $"Last Main: {lastEntry.DisplayName}"
                            : $"Last Read: {lastEntry.DisplayName}";
                        GUI.Label(new Rect(x + pad + 8, cy + 2, w - pad * 2 - 90, 20), lbl, _statusStyle);
                        if (GUI.Button(new Rect(x + w - pad - 76, cy + 1, 72, 22), "Resume"))
                            PlayStory(lastEntry);
                        cy += 28;
                    }
                }
            }

            // Category Tabs
            float tabW = (w - pad * 2 - (Tabs.Length - 1) * 4f) / Tabs.Length;
            for (int i = 0; i < Tabs.Length; i++)
            {
                var prevBg = GUI.backgroundColor;
                if (_selectedCategory == Tabs[i].Cat)
                    GUI.backgroundColor = new Color(0.30f, 0.60f, 1.0f, 1f);

                if (GUI.Button(new Rect(x + pad + i * (tabW + 4f), cy, tabW, 26), Tabs[i].Label))
                {
                    if (_selectedCategory != Tabs[i].Cat)
                    {
                        _selectedCategory = Tabs[i].Cat;
                        // Default Main/Event to Oldest (Chapter 1 -> latest) so reading order is natural!
                        if (_selectedCategory == SceneCategory.Main || _selectedCategory == SceneCategory.Event)
                            _sortMode = SortMode.Oldest;
                        else
                            _sortMode = SortMode.Newest;
                        RebuildFilter();
                    }
                }
                GUI.backgroundColor = prevBg;
            }
            cy += 31;

            // Search bar
            GUI.Label(new Rect(x + pad, cy + 2, 54, 22), "Search:", _statusStyle);
            _searchQuery = GUI.TextField(new Rect(x + pad + 56, cy, w - pad * 2 - 92, 24), _searchQuery ?? "");
            if (_searchQuery != _lastSearchQuery)
            {
                _lastSearchQuery = _searchQuery;
                RebuildFilter();
            }
            if (GUI.Button(new Rect(x + w - pad - 30, cy, 30, 24), "X"))
            {
                _searchQuery = "";
                _lastSearchQuery = "";
                RebuildFilter();
            }
            cy += 29;

            // Filter toggles + Sort By buttons + count
            bool newAdult = GUI.Toggle(new Rect(x + pad, cy, 110, 22), _onlyAdult, " R-18 Only");
            bool newSpine = GUI.Toggle(new Rect(x + pad + 114, cy, 90, 22), _onlySpine, " Spine");
            bool newCached = GUI.Toggle(new Rect(x + pad + 206, cy, 96, 22), _onlyCached, " Cached");
            if (newAdult != _onlyAdult || newSpine != _onlySpine || newCached != _onlyCached)
            {
                _onlyAdult = newAdult;
                _onlySpine = newSpine;
                _onlyCached = newCached;
                RebuildFilter();
            }

            float sortStartX = x + pad + 308;
            GUI.Label(new Rect(sortStartX, cy, 40, 22), "Sort:", _statusStyle);
            float sortBtnX = sortStartX + 40;
            for (int i = 0; i < SortModes.Length; i++)
            {
                var prevBg = GUI.backgroundColor;
                if (_sortMode == SortModes[i].Mode)
                    GUI.backgroundColor = new Color(0.30f, 0.72f, 0.50f, 1f);

                if (GUI.Button(new Rect(sortBtnX + i * 62, cy, 58, 22), SortModes[i].Label))
                {
                    if (_sortMode != SortModes[i].Mode)
                    {
                        _sortMode = SortModes[i].Mode;
                        ApplySort();
                        _scrollY = 0f;
                    }
                }
                GUI.backgroundColor = prevBg;
            }

            GUI.Label(new Rect(x + w - pad - 115, cy, 115, 22), $"{_filtered.Count} / {_allEntries.Count}", _statusStyle);
            cy += 27;

            // Virtualized thumbnail list
            float listTop = cy;
            float listH = Mathf.Max(140f, (y + h) - listTop - 10f);
            float scrollbarW = 18f;
            float listW = w - pad * 2 - scrollbarW - 4f;
            float rowH = 54f;
            float thumbSize = 46f;
            float totalContentH = _filtered.Count * rowH;
            float maxScroll = Mathf.Max(0f, totalContentH - listH);

            Vector2 mouseGui = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (new Rect(x + pad, listTop, listW + scrollbarW + 4f, listH).Contains(mouseGui))
            {
                float wheel = Input.mouseScrollDelta.y;
                if (Mathf.Abs(wheel) > 0.01f)
                    _scrollY = Mathf.Clamp(_scrollY - wheel * rowH * 2.5f, 0f, maxScroll);
            }

            if (maxScroll > 0f)
            {
                _scrollY = GUI.VerticalScrollbar(
                    new Rect(x + pad + listW + 4f, listTop, scrollbarW, listH),
                    _scrollY,
                    Mathf.Min(listH, totalContentH),
                    0f,
                    totalContentH,
                    GUI.skin.verticalScrollbar
                );
                _scrollY = Mathf.Clamp(_scrollY, 0f, maxScroll);
            }
            else
            {
                _scrollY = 0f;
            }

            if (_filtered.Count == 0)
            {
                GUI.Label(new Rect(x + pad + 8, listTop + 8, listW - 16, 26), "No scenes match your filter.", _rowLabelStyle);
            }
            else
            {
                int firstIdx = Mathf.Max(0, Mathf.FloorToInt(_scrollY / rowH));
                int maxVisible = Mathf.FloorToInt(listH / rowH);
                int lastIdx = Mathf.Min(_filtered.Count - 1, firstIdx + maxVisible - 1);

                for (int i = firstIdx; i <= lastIdx; i++)
                {
                    var entry = _filtered[i];
                    float ry = listTop + (i - firstIdx) * rowH;
                    GUI.DrawTexture(new Rect(x + pad, ry, listW, rowH - 3f), (i % 2 == 0) ? _texRowEven : _texRowOdd);

                    var thumbRect = new Rect(x + pad + 4f, ry + 3f, thumbSize, thumbSize);
                    var tex = GetOrRequestThumbnail(entry.ThumbnailKey);
                    if (tex != null)
                        GUI.DrawTexture(thumbRect, tex, ScaleMode.ScaleAndCrop);
                    else
                        GUI.DrawTexture(thumbRect, _texThumbPlaceholder);

                    bool isRead = _readFolders.Contains(entry.FolderPath);
                    float rightReserve = isRead ? 195f : 145f;
                    float textX = x + pad + thumbSize + 12f;
                    float textW = listW - thumbSize - rightReserve;

                    GUI.Label(new Rect(textX, ry + 5f, textW, 22f), entry.DisplayName, _rowLabelStyle);
                    GUI.Label(new Rect(textX, ry + 27f, textW, 18f), entry.FolderPath, _subLabelStyle);

                    if (isRead)
                        GUI.Label(new Rect(x + pad + listW - 182f, ry + 14f, 48f, 22f), "[Read]", _tagReadStyle);

                    GUI.Label(
                        new Rect(x + pad + listW - 130f, ry + 14f, 58f, 22f),
                        entry.IsCached ? "[Cached]" : "[CDN]",
                        entry.IsCached ? _tagCachedStyle : _tagCdnStyle
                    );

                    if (GUI.Button(new Rect(x + pad + listW - 68f, ry + 12f, 62f, 28f), "Play"))
                        PlayStory(entry);
                }
            }

            if (_showSettings)
                DrawSettingsPopup();
        }

        [HideFromIl2Cpp]
        private void DrawSettingsPopup()
        {
            float pw = 420f;
            float ph = 265f;
            float px = (Screen.width - pw) * 0.5f;
            float py = (Screen.height - ph) * 0.5f;

            GUI.DrawTexture(new Rect(px - 2, py - 2, pw + 4, ph + 4), _texBorder);
            GUI.DrawTexture(new Rect(px, py, pw, ph), _texBg);

            GUI.DrawTexture(new Rect(px, py, pw, 32), _texHeader);
            GUI.Label(new Rect(px + 12, py + 2, pw - 95, 28), "Viewer Settings  [F10]", _titleStyle);
            if (GUI.Button(new Rect(px + pw - 76, py + 4, 68, 24), "Close"))
            {
                _showSettings = false;
                if (_settingsDirty) SaveSettingsFile();
                SyncAdventurePause();
                return;
            }

            float sy = py + 44f;
            bool audioChanged = false;
            bool opacityChanged = false;

            float newBgm = DrawSettingSlider(px + 14, sy, pw - 28, "BGM Volume", _bgmVolume);
            if (Mathf.Abs(newBgm - _bgmVolume) > 0.001f) { _bgmVolume = newBgm; audioChanged = true; }
            sy += 44f;

            float newSe = DrawSettingSlider(px + 14, sy, pw - 28, "SE Volume", _seVolume);
            if (Mathf.Abs(newSe - _seVolume) > 0.001f) { _seVolume = newSe; audioChanged = true; }
            sy += 44f;

            float newVoice = DrawSettingSlider(px + 14, sy, pw - 28, "Voice Volume", _voiceVolume);
            if (Mathf.Abs(newVoice - _voiceVolume) > 0.001f) { _voiceVolume = newVoice; audioChanged = true; }
            sy += 44f;

            float newOp = DrawSettingSlider(px + 14, sy, pw - 28, "Textbox Opacity", _textboxOpacity);
            if (Mathf.Abs(newOp - _textboxOpacity) > 0.001f) { _textboxOpacity = newOp; opacityChanged = true; }
            sy += 46f;

            if (audioChanged)
            {
                _settingsDirty = true;
                ApplyAudioVolumes();
                SaveSettingsFile();
            }
            if (opacityChanged)
            {
                _settingsDirty = true;
                ApplyTextboxOpacity();
                SaveSettingsFile();
            }

            if (GUI.Button(new Rect(px + 14, sy, 130, 26), "Reset Defaults"))
            {
                _bgmVolume = 0.8f;
                _seVolume = 0.8f;
                _voiceVolume = 1.0f;
                _textboxOpacity = 1.0f;
                ApplyAudioVolumes();
                ApplyTextboxOpacity();
                SaveSettingsFile();
            }
            if (GUI.Button(new Rect(px + pw - 104, sy, 90, 26), "Done"))
            {
                _showSettings = false;
                if (_settingsDirty) SaveSettingsFile();
                SyncAdventurePause();
            }
        }

        [HideFromIl2Cpp]
        private float DrawSettingSlider(float x, float y, float w, string label, float value)
        {
            int pct = Mathf.RoundToInt(value * 100f);
            GUI.Label(new Rect(x, y, 160, 20), label, _rowLabelStyle);
            GUI.Label(new Rect(x + w - 48, y, 48, 20), $"{pct}%", _statusStyle);

            float barY = y + 21f;
            float btnW = 28f;
            float trackX = x + btnW + 4f;
            float trackW = w - (btnW + 4f) * 2f;

            if (GUI.Button(new Rect(x, barY - 2f, btnW, 20f), "-"))
                value = Mathf.Clamp01(Mathf.Round((value - 0.1f) * 10f) / 10f);

            // HorizontalScrollbar (verified unstripped in IL2CPP): size=0.12 gives a smooth 0..1 draggable thumb
            float raw = GUI.HorizontalScrollbar(new Rect(trackX, barY, trackW, 18f), value, 0.12f, 0f, 1.12f, GUI.skin.horizontalScrollbar);
            value = Mathf.Clamp01(raw);

            if (GUI.Button(new Rect(x + w - btnW, barY - 2f, btnW, 20f), "+"))
                value = Mathf.Clamp01(Mathf.Round((value + 0.1f) * 10f) / 10f);

            return value;
        }

        [HideFromIl2Cpp]
        public void PlayStory(StoryEntry entry)
        {
            try
            {
                string pathToPlay = _pathMode switch
                {
                    0 => entry.FolderPath,
                    1 => entry.RelativePath,
                    _ => entry.FullKey
                };

                Plugin.Log.LogInfo($"[StoryViewer] Playing scene: {entry.DisplayName} | path='{pathToPlay}'");
                _currentPlayingFolder = entry.FolderPath;
                _nowPlaying = entry.DisplayName;
                _statusMessage = $"Loading {entry.DisplayName}...";
                IsPlayingFromViewer = true;
                _showWindow = false;
                _showSettings = false;
                SyncAdventurePause();

                // Record reading history
                _readFolders.Add(entry.FolderPath);
                _lastReadFolder = entry.FolderPath;
                if (entry.Category == SceneCategory.Main)
                    _lastReadMainFolder = entry.FolderPath;
                SaveHistoryFile();

                var advCtrl2 = UnityEngine.Object.FindObjectOfType<AdventureController2>();
                if (advCtrl2 != null && advCtrl2.gameObject.activeInHierarchy)
                {
                    Plugin.Log.LogInfo("[StoryViewer] Reusing active AdventureController2.Play()");
                    EnsureAdventureUiInteractive();
                    ApplyAudioVolumes();
                    Action onEnd = () =>
                    {
                        Plugin.Log.LogInfo("[StoryViewer] AdventureController2 playback finished.");
                        OnViewerSceneEnded();
                    };
                    advCtrl2.Play(pathToPlay, onEnd, true);
                    entry.IsCached = true;
                    return;
                }

                var gm = GManager.Instance;
                Plugin.Log.LogInfo($"[StoryViewer] ActiveScene='{SceneManager.GetActiveScene().name}', GManager={(gm != null)}, SceneChanger={(gm?.SceneChanger != null)}");

                if (gm != null && gm.SceneChanger != null)
                {
                    var param = new AdventureSceneParam();
                    param.ScriptPath = pathToPlay;

                    Plugin.Log.LogInfo($"[StoryViewer] Transitioning to '{SceneConst.ADVENTURE}' via SceneChanger.Jump");
                    gm.SceneChanger.Jump(
                        SceneConst.ADVENTURE,
                        param,
                        SceneChanger.TransitionMode.SimpleFade,
                        false,
                        default
                    );
                    entry.IsCached = true;
                    return;
                }

                Plugin.Log.LogInfo("[StoryViewer] SceneChanger unavailable -> loading Assets/Scone/Scenes/Adventure.unity directly via Addressables!");
                IsUsingDirectAdventureLoad = true;
                _pendingScenePath = pathToPlay;
                Addressables.LoadSceneAsync("Assets/Scone/Scenes/Adventure.unity", LoadSceneMode.Single, true, 100);
                entry.IsCached = true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[StoryViewer] Failed to play scene: {ex}");
                _statusMessage = $"Play error: {ex.Message}";
                IsPlayingFromViewer = false;
                _showWindow = true;
            }
        }

        [HideFromIl2Cpp]
        private void EnsureAdventureUiInteractive()
        {
            try
            {
                var es = EventSystem.current ?? UnityEngine.Object.FindObjectOfType<EventSystem>();
                if (es == null)
                {
                    var esGo = new GameObject("StoryViewerEventSystem");
                    UnityEngine.Object.DontDestroyOnLoad(esGo);
                    es = esGo.AddComponent<EventSystem>();
                    esGo.AddComponent<StandaloneInputModule>();
                    Plugin.Log.LogInfo("[StoryViewer] Created EventSystem + StandaloneInputModule for UGUI buttons!");
                }
                else
                {
                    if (!es.gameObject.activeInHierarchy) es.gameObject.SetActive(true);
                    if (!es.enabled) es.enabled = true;
                }

                var gm = GManager.Instance;
                if (gm != null && gm.BootUI != null && gm.BootUI.gameObject.activeSelf)
                {
                    Plugin.Log.LogInfo($"[StoryViewer] Hiding GManager.BootUI ('{gm.BootUI.gameObject.name}') so it cannot block Adventure UI clicks.");
                    gm.BootUI.gameObject.SetActive(false);
                }

                var canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
                foreach (var c in canvases)
                {
                    if (c == null || !c.gameObject.activeInHierarchy) continue;
                    string cname = c.gameObject.name;
                    if (cname.Contains("TouchBlock", StringComparison.OrdinalIgnoreCase) ||
                        cname.Contains("BootUI", StringComparison.OrdinalIgnoreCase))
                    {
                        c.gameObject.SetActive(false);
                        Plugin.Log.LogInfo($"[StoryViewer] Disabled blocker Canvas '{cname}'");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[StoryViewer] EnsureAdventureUiInteractive error: {ex}");
            }
        }

        [HideFromIl2Cpp]
        private void StopCurrentScene()
        {
            try
            {
                var advCtrl2 = UnityEngine.Object.FindObjectOfType<AdventureController2>();
                if (advCtrl2 != null)
                    advCtrl2.DeletePlayer();
                AdventureUtil.VoiceStop();
                OnViewerSceneEnded();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[StoryViewer] Stop error: {ex}");
            }
        }
    }
}
