using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Web.WebView2.Core;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.UI.ApplicationSettings;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private const string SkinCacheFileName = "skin_cache.png";

        private string playerName = "Player";
        private bool panelOpen;
        private bool profileInitStarted;
        private int skinRequest;

        private string savedLoader = "Vanilla";
        private string? savedVersion;
        private string? startupVersion;
        private string? lastInstalledVersion;
        private bool fltReleases = true, fltSnapshots, fltBeta, fltAlpha;
        private bool restoringUi;
        private bool uiReady;

        private bool profilePageReady;
        private string? skinSourceVersion;

        private static readonly Regex NickRegex = new("^[A-Za-z0-9_]{3,16}$", RegexOptions.Compiled);

        private double SidePanelWidth
        {
            get
            {
                double windowWidth = 1200;
                try
                {
                    var size = this.AppWindow.ClientSize;
                    double scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
                    if (size.Width > 0 && scale > 0)
                        windowWidth = size.Width / scale;
                }
                catch { }

                double width = windowWidth * 0.30;
                return Math.Clamp(width, 360, 600);
            }
        }

        private string SettingsFile => System.IO.Path.Combine(ConfigDir, "settings.json");

        private static bool ReadBool(JsonElement root, string name, bool fallback) =>
            root.TryGetProperty(name, out var p)
            && (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False)
                ? p.GetBoolean()
                : fallback;

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsFile)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
                var r = doc.RootElement;

                if (r.TryGetProperty("nick", out var n) && n.GetString() is string nick && NickRegex.IsMatch(nick))
                    playerName = nick;

                if (r.TryGetProperty("loader", out var l) && l.GetString() is string loader
                    && (loader is "Vanilla" or "Forge" or "Fabric" or "NeoForge"))
                    savedLoader = loader;

                if (r.TryGetProperty("version", out var v) && v.GetString() is string ver && ver.Length > 0)
                {
                    savedVersion = ver;
                    startupVersion = ver;
                }

                if (r.TryGetProperty("lastInstalled", out var li) && li.GetString() is string last && last.Length > 0)
                    lastInstalledVersion = last;

                fltReleases = ReadBool(r, "releases", true);
                fltSnapshots = ReadBool(r, "snapshots", false);
                fltBeta = ReadBool(r, "beta", false);
                fltAlpha = ReadBool(r, "alpha", false);
                setupSkipped = ReadBool(r, "setupSkipped", false);
                playsAsGuest = ReadBool(r, "guest", false);

                if (r.TryGetProperty("theme", out var th) && th.GetString() is string theme
                    && (theme is "system" or "light" or "dark"))
                    themeSetting = theme;

                if (r.TryGetProperty("language", out var lg) && lg.GetString() is string lang
                    && (lang is "ru" or "en"))
                    langSetting = lang;

                if (r.TryGetProperty("gameDir", out var gd) && gd.GetString() is string gdir && gdir.Length > 0)
                    gameDirSetting = gdir;

                if (r.TryGetProperty("ramMb", out var rm) && rm.ValueKind == JsonValueKind.Number && rm.TryGetInt32(out int ram))
                    ramMb = ram;
            }
            catch (Exception ex)
            {
                Log($"Ошибка чтения настроек: {ex.Message}");
            }
        }

        private void SaveSettings()
        {
            if (path == null) return;

            try
            {
                Directory.CreateDirectory(ConfigDir);
                File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new
                {
                    nick = playerName,
                    loader = savedLoader,
                    version = savedVersion,
                    lastInstalled = lastInstalledVersion,
                    releases = fltReleases,
                    snapshots = fltSnapshots,
                    beta = fltBeta,
                    alpha = fltAlpha,
                    setupSkipped = setupSkipped,
                    guest = playsAsGuest,
                    theme = themeSetting,
                    language = langSetting,
                    ramMb = ramMb,
                    gameDir = gameDirSetting
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Log($"Ошибка записи настроек: {ex.Message}");
            }
        }

        private void RestoreUiFromSettings()
        {
            restoringUi = true;
            try
            {
                ShowReleasesCheckBox.IsChecked = fltReleases;
                ShowSnapshotsCheckBox.IsChecked = fltSnapshots;
                ShowBetaCheckBox.IsChecked = fltBeta;
                ShowAlphaCheckBox.IsChecked = fltAlpha;

                foreach (var item in VersionTypeComboBox.Items)
                {
                    if (item is Microsoft.UI.Xaml.Controls.ComboBoxItem cbi
                        && cbi.Content?.ToString() == savedLoader)
                    {
                        VersionTypeComboBox.SelectedItem = cbi;
                        break;
                    }
                }
            }
            finally
            {
                restoringUi = false;
            }
        }

        private void MenuButton_Click(object sender, RoutedEventArgs e) => SetSidePanelOpen(!panelOpen);
        private void CloseSidePanel_Click(object sender, RoutedEventArgs e) => SetSidePanelOpen(false);
        private void SidePanelScrim_Tapped(object sender, TappedRoutedEventArgs e) => SetSidePanelOpen(false);

        private async void SetSidePanelOpen(bool open)
        {
            if (open == panelOpen) return;
            panelOpen = open;

            double width = SidePanelWidth;

            if (open)
            {
                if (settingsOpen) SetSettingsOpen(false);

                SidePanel.Width = width;
                SidePanelTransform.X = -width;

                SidePanel.Visibility = Visibility.Visible;
                SidePanelScrim.Visibility = Visibility.Visible;
            }

            var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
            var duration = new Duration(TimeSpan.FromMilliseconds(240));

            var slide = new DoubleAnimation
            {
                To = open ? 0 : -width,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(slide, SidePanelTransform);
            Storyboard.SetTargetProperty(slide, "X");

            var fade = new DoubleAnimation { To = open ? 1 : 0, Duration = duration };
            Storyboard.SetTarget(fade, SidePanelScrim);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var sb = new Storyboard();
            sb.Children.Add(slide);
            sb.Children.Add(fade);
            sb.Completed += (_, _) =>
            {
                if (!panelOpen)
                {
                    SidePanel.Visibility = Visibility.Collapsed;
                    SidePanelScrim.Visibility = Visibility.Collapsed;
                }
            };
            sb.Begin();

            if (open) await EnsureProfileAsync();
        }

        private void AppWindow_Changed(Microsoft.UI.Windowing.AppWindow sender,
                               Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
        {
            if (!args.DidSizeChange) return;

            if (panelOpen) SidePanel.Width = SidePanelWidth;
            if (settingsOpen) SettingsPanel.Width = SettingsPanelWidth;
        }

        private async Task EnsureProfileAsync()
        {
            UpdateProfilePanelUi();
            if (!WebInstalled || !LoggedIn) return;

            if (profileInitStarted) return;
            profileInitStarted = true;

            try
            {
                ProfileWebView.DefaultBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);

                await ProfileWebView.EnsureCoreWebView2Async();
                var core = ProfileWebView.CoreWebView2;

                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;

                ProfileWebView.NavigationCompleted += async (_, _) =>
                {
                    WebViewLoadingRing.Visibility = Visibility.Collapsed;
                    profilePageReady = true;
                    await PushProfileStateAsync();
                };

                WriteProfilePage();
                core.SetVirtualHostNameToFolderMapping(WebHost, ExtrasDir, CoreWebView2HostResourceAccessKind.Allow);
                core.Navigate($"https://{WebHost}/profile.html");
            }
            catch (Exception ex)
            {
                profileInitStarted = false;
                WebViewLoadingRing.Visibility = Visibility.Collapsed;
                Log($"[Profile] Ошибка WebView2: {ex}");
            }
        }

        private async Task PushProfileStateAsync()
        {
            var core = ProfileWebView.CoreWebView2;
            if (core == null) return;

            await core.ExecuteScriptAsync($"setNick({JsonSerializer.Serialize(playerName)})");
            await PushProfileThemeAsync();
            skinSourceVersion = null;
            await LoadSkinAsync();
        }

        private string SkinCachePath =>
            System.IO.Path.Combine(ConfigDir, SkinCacheFileName);

        private static bool LooksLikeLoader(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("forge") || n.Contains("fabric") || n.Contains("quilt")
                || n.Contains("optifine") || n.Contains("liteloader");
        }

        private string? ResolveSkinVersion()
        {
            if (VersionComboBox?.SelectedItem is string sel && IsVanillaInstalled(sel))
                return sel;

            if (lastInstalledVersion != null && IsVanillaInstalled(lastInstalledVersion))
                return lastInstalledVersion;

            try
            {
                string versionsDir = System.IO.Path.Combine(path.BasePath, "versions");
                if (Directory.Exists(versionsDir))
                {
                    return Directory.GetDirectories(versionsDir)
                        .Select(d => System.IO.Path.GetFileName(d))
                        .Where(n => !LooksLikeLoader(n) && IsVanillaInstalled(n))
                        .OrderByDescending(n => File.GetLastWriteTimeUtc(
                            System.IO.Path.Combine(versionsDir, n, n + ".jar")))
                        .FirstOrDefault();
                }
            }
            catch (Exception ex)
            {
                Log($"[Skin] Ошибка поиска скачанных версий: {ex.Message}");
            }
            return null;
        }

        private async Task LoadSkinAsync()
        {
            var core = ProfileWebView?.CoreWebView2;
            if (core == null || !profilePageReady) return;

            string? version = ResolveSkinVersion();
            string sourceKey = File.Exists(MySkinFile) && !string.IsNullOrEmpty(skinAppliedNick) && string.Equals(skinAppliedNick, playerName, StringComparison.OrdinalIgnoreCase)
                ? "(custom)"
                : (version ?? "(mojang)");

            if (sourceKey == skinSourceVersion) return;

            int id = ++skinRequest;
            await core.ExecuteScriptAsync("setStatus('Загрузка...')");

            byte[]? png = null;
            bool slim = false;
            bool fromJar = false;

            if (File.Exists(MySkinFile) && !string.IsNullOrEmpty(skinAppliedNick) && string.Equals(skinAppliedNick, playerName, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    png = await File.ReadAllBytesAsync(MySkinFile);
                    if (File.Exists(MySkinMetaFile))
                    {
                        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(MySkinMetaFile));
                        slim = doc.RootElement.TryGetProperty("slim", out var s) && s.GetBoolean();
                    }
                    fromJar = true;
                    skinSourceVersion = "(custom)";
                }
                catch (Exception ex)
                {
                    Log($"[Skin] Ошибка чтения кастомного скина: {ex.Message}");
                }
            }

            if (png == null && version != null)
            {
                (png, slim) = await LoadVanillaSkinFromJarAsync(version);
                fromJar = png != null;
                skinSourceVersion = fromJar ? version : "(mojang)";
            }

            if (png == null)
            {
                (png, slim) = await LoadCachedMojangSkinAsync();
                skinSourceVersion = "(mojang)";
            }

            if (png == null)
            {
                (png, slim) = await FetchSkinFromMojangAsync("MHF_Steve");
                if (png != null)
                    await SaveMojangSkinCacheAsync(png, slim);
                skinSourceVersion = "(mojang)";
            }

            if (id != skinRequest) return;

            if (png == null || png.Length == 0)
            {
                Log("[Skin] Модель не найдена ни в .jar, ни в кеше, ни на Mojang");
                await core.ExecuteScriptAsync("setStatus('')");
                return;
            }

            Log($"[Skin] Модель из: {skinSourceVersion}");

            string dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
            await core.ExecuteScriptAsync(
                $"setSkin({JsonSerializer.Serialize(dataUrl)}, {(slim ? "true" : "false")})");
        }

        private void NoteVersionInstalled(string mcVersion)
        {
            if (!IsVanillaInstalled(mcVersion)) return;

            if (lastInstalledVersion != mcVersion)
            {
                lastInstalledVersion = mcVersion;
                SaveSettings();
            }
            _ = LoadSkinAsync();
        }

        private async Task<(byte[]? Png, bool Slim)> LoadVanillaSkinFromJarAsync(string versionName)
        {
            try
            {
                string jarPath = System.IO.Path.Combine(path.BasePath, "versions", versionName, versionName + ".jar");
                if (!File.Exists(jarPath))
                {
                    Log($"[Skin] .jar версии не найден: {jarPath}");
                    return (null, false);
                }

                return await Task.Run(() =>
                {
                    using var zip = ZipFile.OpenRead(jarPath);

                    var candidates = new (string Path, bool Slim)[]
                    {
                        ("assets/minecraft/textures/entity/player/wide/steve.png", false),
                        ("assets/minecraft/textures/entity/steve.png", false),
                        ("mob/char.png", false),
                        ("char.png", false),
                        ("assets/minecraft/textures/entity/player/slim/alex.png", true),
                        ("assets/minecraft/textures/entity/alex.png", true),
                    };

                    foreach (var c in candidates)
                    {
                        var entry = zip.GetEntry(c.Path);
                        if (entry == null) continue;

                        using var stream = entry.Open();
                        using var ms = new MemoryStream();
                        stream.CopyTo(ms);

                        byte[] png = ms.ToArray();
                        Log($"[Skin] Скин из .jar ({versionName}): {c.Path} ({png.Length} байт)");
                        return (png, c.Slim);
                    }

                    Log($"[Skin] В .jar {versionName} не найдено стандартных скинов");
                    return ((byte[]?)null, false);
                });
            }
            catch (Exception ex)
            {
                Log($"[Skin] Ошибка чтения .jar {versionName}: {ex.Message}");
                return (null, false);
            }
        }

        private async Task<(byte[]? Png, bool Slim)> LoadCachedMojangSkinAsync()
        {
            try
            {
                if (!File.Exists(SkinCachePath)) return (null, false);

                byte[] png = await File.ReadAllBytesAsync(SkinCachePath);
                bool slim = false;

                string metaPath = System.IO.Path.ChangeExtension(SkinCachePath, ".json");
                if (File.Exists(metaPath))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(metaPath));
                        slim = doc.RootElement.TryGetProperty("slim", out var s) && s.GetBoolean();
                    }
                    catch { }
                }

                Log($"[Skin] Использую кеш скина: {SkinCachePath} ({png.Length} байт)");
                return (png, slim);
            }
            catch (Exception ex)
            {
                Log($"[Skin] Ошибка чтения кеша: {ex.Message}");
                return (null, false);
            }
        }

        private async Task SaveMojangSkinCacheAsync(byte[] png, bool slim)
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                await File.WriteAllBytesAsync(SkinCachePath, png);

                string metaPath = System.IO.Path.ChangeExtension(SkinCachePath, ".json");
                await File.WriteAllTextAsync(metaPath, JsonSerializer.Serialize(new { slim }));
                Log($"[Skin] Кеш скина сохранён: {SkinCachePath}");
            }
            catch (Exception ex)
            {
                Log($"[Skin] Ошибка записи кеша: {ex.Message}");
            }
        }

        private async Task<(byte[]? Png, bool Slim)> FetchSkinFromMojangAsync(string nick)
        {
            try
            {
                string? uuid = await LookupUuidAsync(nick);
                if (uuid == null) return (null, false);

                string sessionJson = await http.GetStringAsync(
                    $"https://sessionserver.mojang.com/session/minecraft/profile/{uuid}");

                using var doc = JsonDocument.Parse(sessionJson);
                foreach (var prop in doc.RootElement.GetProperty("properties").EnumerateArray())
                {
                    if (prop.GetProperty("name").GetString() != "textures") continue;

                    string b64 = prop.GetProperty("value").GetString()!;
                    using var tex = JsonDocument.Parse(Convert.FromBase64String(b64));

                    var skin = tex.RootElement.GetProperty("textures").GetProperty("SKIN");
                    string url = skin.GetProperty("url").GetString()!;
                    bool slim = skin.TryGetProperty("metadata", out var meta)
                                && meta.TryGetProperty("model", out var model)
                                && model.GetString() == "slim";

                    byte[] png = await http.GetByteArrayAsync(url);
                    Log($"[Skin] Скин с Mojang: {nick} ({png.Length} байт)");
                    return (png, slim);
                }
            }
            catch (HttpRequestException ex) when ((int?)ex.StatusCode == 429)
            {
                Log($"[Skin] Mojang 429 (rate limit) — подожди немного, используется кеш/локальный файл.");
            }
            catch (Exception ex)
            {
                Log($"[Skin] Mojang {nick}: {ex.Message}");
            }
            return (null, false);
        }

        private async Task<string?> LookupUuidAsync(string nick)
        {
            string[] urls =
            {
                $"https://api.minecraftservices.com/minecraft/profile/lookup/name/{Uri.EscapeDataString(nick)}",
                $"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(nick)}"
            };

            foreach (string url in urls)
            {
                try
                {
                    string json = await http.GetStringAsync(url);
                    if (string.IsNullOrWhiteSpace(json)) continue;

                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("id", out var id) && id.GetString() is string s)
                        return s;
                }
                catch { }
            }
            return null;
        }

        private const string ProfileHtml = """
<!DOCTYPE html>
<html lang="ru" class="/*THEME_CLASS*/">
<head>
<meta charset="utf-8">
<script src="skinview3d.bundle.js"></script>
<style>
/*FONT_FACE*/
  :root {
    --bg: #2A2A30; --fg: #fff; --accent: #10B981; --shadow: #000;
    --tag-bg: rgba(0, 0, 0, .45); --tag-bg-hover: rgba(0, 0, 0, .55); --tag-bg-edit: rgba(0, 0, 0, .6);
    --tag-border: rgba(255, 255, 255, .14); --tag-border-hover: rgba(255, 255, 255, .35);
  }
  :root.light {
    --bg: #F2F2F5; --fg: #18181B; --shadow: transparent;
    --tag-bg: rgba(0, 0, 0, .06); --tag-bg-hover: rgba(0, 0, 0, .10); --tag-bg-edit: rgba(0, 0, 0, .12);
    --tag-border: rgba(0, 0, 0, .18); --tag-border-hover: rgba(0, 0, 0, .40);
  }
  html, body {
    margin: 0; height: 100%; background: var(--bg); overflow: hidden;
    font-family: 'Press Start 2P', Consolas, monospace; color: var(--fg);
    -webkit-user-select: none; user-select: none;
  }
  #app {
    height: 100%; box-sizing: border-box; padding: 14px 16px 12px;
    display: flex; flex-direction: column; align-items: center;
  }

  #tag {
    width: 140px; height: 36px; box-sizing: border-box;
    padding: 0 10px; cursor: default;
    background: var(--tag-bg);
    border: 2px solid var(--tag-border);
    display: flex; align-items: center; justify-content: center;
    transition: border-color .15s, background .15s;
  }

  #nick {
    font: inherit; font-size: 11px; color: var(--fg); text-align: center;
    text-shadow: 2px 2px 0 var(--shadow); width: 100%;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
  }

  #stage { position: relative; flex: 1; width: 100%; min-height: 0; margin-top: 8px; overflow: hidden; }
  #skin { display: block; margin: 0 auto; }

  #loader {
    position: absolute; top: 50%; left: 50%;
    width: 24px; height: 24px; margin: -12px 0 0 -12px;
    border: 3px solid rgba(255,255,255,0.2); border-top-color: var(--accent);
    border-radius: 50%; animation: spin 0.8s linear infinite; display: none;
    pointer-events: none; z-index: 10;
  }
  @keyframes spin { to { transform: rotate(360deg); } }
</style>
</head>
<body>
<div id="app">
  <div id="tag">
    <div id="nick">Player</div>
  </div>
  <div id="stage">
    <canvas id="skin"></canvas>
    <div id="loader"></div>
  </div>
</div>

<script>
  const nickEl = document.getElementById('nick');
  const stage = document.getElementById('stage');
  const canvas = document.getElementById('skin');
  const loader = document.getElementById('loader');

  let viewer = null;
  let no3d = false;

  window.setTheme = function (t) {
    document.documentElement.classList.toggle('light', t === 'light');
  };

  window.setNick = function (n) {
    nickEl.textContent = n;
  };

  window.setStatus = function (text) {
    if (no3d) return;
    if (text && text.length > 0) {
      loader.style.display = 'block';
    } else {
      loader.style.display = 'none';
    }
  };

  window.setSkin = function (url, slim) {
    if (!viewer) return;
    viewer.loadSkin(url, { model: slim ? 'slim' : 'default' });
    loader.style.display = 'none';
    setTimeout(applyModelRotation, 0);
  };

  function resize() {
    if (!viewer) return;
    const r = stage.getBoundingClientRect();
    viewer.width = Math.max(120, Math.floor(r.width));
    viewer.height = Math.max(120, Math.floor(r.height));
  }

  function applyModelRotation() {
    if (!viewer) return;
    const obj = viewer.playerObject || (viewer.player && viewer.player.object);
    if (obj) {
      obj.rotation.y = 0.6;
      obj.rotation.x = 0;
      obj.rotation.z = 0;
      return;
    }
    requestAnimationFrame(applyModelRotation);
  }

  function initViewer() {
    if (typeof skinview3d === 'undefined') {
      no3d = true;
      loader.style.display = 'none';
      const note = document.createElement('div');
      note.textContent = '3D-модель появится после первого запуска с интернетом';
      note.style.cssText = 'position:absolute;left:0;right:0;top:42%;padding:0 24px;' +
        'text-align:center;font-size:8px;line-height:14px;color:#A1A1AA;';
      stage.appendChild(note);
      return;
    }

    viewer = new skinview3d.SkinViewer({ canvas: canvas, width: 280, height: 380 });

    if (viewer.controls) {
      viewer.controls.enabled = false;
      viewer.controls.enableRotate = false;
      viewer.controls.enableZoom = false;
      viewer.controls.enablePan = false;
    }

    try {
      viewer.fov = 20;
      viewer.zoom = 0.6;
    } catch (e) {}

    applyModelRotation();

    try {
      const Anim = skinview3d.IdleAnimation;
      if (viewer.animations && viewer.animations.add) viewer.animations.add(Anim);
      else viewer.animation = new Anim();
    } catch (e) {}

    new ResizeObserver(resize).observe(stage);
    resize();
  }

  window.addEventListener('load', initViewer);
</script>
</body>
</html>
""";
    }
}