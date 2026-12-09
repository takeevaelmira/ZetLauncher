using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Installer.Forge;
using CmlLib.Core.Installer.NeoForge;
using CmlLib.Core.Installers;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.VersionMetadata;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow : Window
    {
        private MinecraftPath path = null!;
        private MinecraftLauncher launcher = null!;
        private MinecraftLauncher offlineLauncher = null!;
        private static readonly HttpClient http = new();

        private List<IVersionMetadata> allVersions = new();
        private readonly Dictionary<string, HashSet<string>> loaderSupport = new();
        private bool isBusy;
        private string stage = "stage.download";
        private readonly object logLock = new();

        private static readonly SolidColorBrush GreenBrush = new(Color.FromArgb(255, 16, 185, 129));
        private static readonly SolidColorBrush GrayBrush = new(Color.FromArgb(255, 63, 63, 70));

        public MainWindow()
        {
            this.InitializeComponent();

            SidePanel.Width = SidePanelWidth;
            SidePanelTransform.X = -SidePanelWidth;

            this.AppWindow.Changed += AppWindow_Changed;

            LoadAccount();
            LoadSettings();
            CreateLaunchers(ResolveGameDir());

            uiReady = true;
            RestoreUiFromSettings();
            InitSettings();
            InitDownloads();
            InitSkins();

            StartNetworkWatcher();

            RootGrid.Loaded += async (_, _) => await ShowWelcomeIfNeededAsync();
            LoadMinecraftVersionsAsync();
        }

        private void Log(string msg)
        {
            try
            {
                lock (logLock)
                {
                    Directory.CreateDirectory(ConfigDir);
                    File.AppendAllText(System.IO.Path.Combine(ConfigDir, "launcher.log"),
                        $"{DateTime.Now:HH:mm:ss} {msg}{Environment.NewLine}");
                }
            }
            catch { }
            Debug.WriteLine(msg);
        }

        private async void LoadMinecraftVersionsAsync() => await ReloadVersionsAsync();

        private string SelectedLoader =>
            (VersionTypeComboBox?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Vanilla";

        private bool IsModded => SelectedLoader != "Vanilla";

        private void VersionTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!uiReady || FiltersPanel == null || ModsFolderButton == null) return;
            FiltersPanel.Visibility = IsModded ? Visibility.Collapsed : Visibility.Visible;
            ModsFolderButton.Visibility = IsModded ? Visibility.Visible : Visibility.Collapsed;

            if (!restoringUi)
            {
                savedLoader = SelectedLoader;
                SaveSettings();
            }

            RefreshVersionList();
        }

        private void ModsFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string modsDir = System.IO.Path.Combine(path.BasePath, "mods");
            Directory.CreateDirectory(modsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{modsDir}\"") { UseShellExecute = true });
        }

        private async Task<HashSet<string>> GetLoaderSupportAsync(string loader)
        {
            if (loaderSupport.TryGetValue(loader, out var cached)) return cached;

            var result = new HashSet<string>();

            switch (loader)
            {
                case "Fabric":
                    {
                        string json = await http.GetStringAsync("https://meta.fabricmc.net/v2/versions/game");
                        using var doc = JsonDocument.Parse(json);
                        foreach (var el in doc.RootElement.EnumerateArray())
                            if (el.GetProperty("stable").GetBoolean())
                                result.Add(el.GetProperty("version").GetString()!);
                        break;
                    }
                case "Forge":
                    {
                        string json = await http.GetStringAsync(
                            "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
                        using var doc = JsonDocument.Parse(json);
                        foreach (var promo in doc.RootElement.GetProperty("promos").EnumerateObject())
                        {
                            string key = promo.Name;
                            int idx = key.LastIndexOf('-');
                            if (idx > 0) result.Add(key[..idx]);
                        }
                        break;
                    }
                case "NeoForge":
                    {
                        string xml = await http.GetStringAsync(
                            "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml");
                        var doc = XDocument.Parse(xml);
                        foreach (var v in doc.Descendants("version").Select(x => x.Value))
                        {
                            if (v.StartsWith("1."))
                            {
                                int dash = v.IndexOf('-');
                                if (dash > 0) result.Add(v[..dash]);
                                continue;
                            }
                            var parts = v.Split('.', '-');
                            if (parts.Length >= 2 && int.TryParse(parts[0], out int major)
                                && int.TryParse(parts[1], out int minor) && major < 26)
                            {
                                result.Add(minor == 0 ? $"1.{major}" : $"1.{major}.{minor}");
                            }
                        }
                        break;
                    }
            }

            loaderSupport[loader] = result;
            return result;
        }

        private async void RefreshVersionList()
        {
            if (VersionComboBox == null || !versionsLoaded) return;

            ScanLocalVersions();

            string? previous = (VersionComboBox.SelectedItem as string) ?? startupVersion;
            List<string> filtered;

            if (!IsModded)
            {
                bool showReleases = ShowReleasesCheckBox?.IsChecked ?? true;
                bool showSnapshots = ShowSnapshotsCheckBox?.IsChecked ?? false;
                bool showBeta = ShowBetaCheckBox?.IsChecked ?? false;
                bool showAlpha = ShowAlphaCheckBox?.IsChecked ?? false;

                bool Passes(string? type)
                {
                    switch ((type ?? string.Empty).ToLowerInvariant())
                    {
                        case "release": return showReleases;
                        case "snapshot": return showSnapshots;
                        case "old_beta": return showBeta;
                        case "old_alpha": return showAlpha;
                        default: return false;
                    }
                }

                if (isOnline && allVersions.Count > 0)
                {
                    filtered = allVersions
                        .Where(v =>
                        {
                            string lowerName = v.Name.ToLowerInvariant();

                            if (lowerName.Contains("forge") || lowerName.Contains("fabric")
                                || lowerName.Contains("quilt") || lowerName.Contains("optifine")
                                || lowerName.Contains("liteloader"))
                                return false;

                            return Passes(v.Type);
                        })
                        .Select(v => v.Name)
                        .ToList();
                }
                else
                {
                    filtered = localVersions.Values
                        .Where(v => (v.HasVanilla || v.Loaders.Count > 0) && Passes(v.Type))
                        .OrderByDescending(v => v.Released)
                        .Select(v => v.Name)
                        .ToList();
                }
            }
            else
            {
                string loader = SelectedLoader;
                var installed = new HashSet<string>(
                    localVersions.Values.Where(v => v.Loaders.Contains(loader)).Select(v => v.Name));
                var supported = new HashSet<string>();

                if (isOnline && allVersions.Count > 0)
                {
                    VersionComboBox.ItemsSource = null;
                    VersionComboBox.PlaceholderText = Tr("loadingVersions");

                    try
                    {
                        supported = await GetLoaderSupportAsync(loader);
                        if (loader != SelectedLoader) return;
                    }
                    catch (Exception ex)
                    {
                        Log($"Ошибка списка {loader}: {ex.Message}");
                    }
                }

                if (isOnline && allVersions.Count > 0 && supported.Count > 0)
                {
                    filtered = allVersions
                        .Where(v => installed.Contains(v.Name)
                                    || ((v.Type ?? "") == "release" && supported.Contains(v.Name)))
                        .Select(v => v.Name)
                        .ToList();
                }
                else
                {
                    filtered = localVersions.Values
                        .Where(v => v.Loaders.Contains(loader))
                        .OrderByDescending(v => v.Released)
                        .Select(v => v.Name)
                        .ToList();
                }
            }

            refreshingList = true;
            try
            {
                VersionComboBox.ItemsSource = filtered;

                if (filtered.Count > 0)
                {
                    VersionComboBox.SelectedItem =
                        previous != null && filtered.Contains(previous) ? previous : filtered[0];
                    VersionComboBox.PlaceholderText = Tr("selectVersion");
                }
                else
                {
                    VersionComboBox.PlaceholderText =
                        isOnline ? Tr("noFilterVersions") : Tr("noDownloaded");
                }
            }
            finally
            {
                refreshingList = false;
            }

            startupVersion = null;

            if (VersionComboBox.SelectedItem is string cur && savedVersion != cur)
            {
                savedVersion = cur;
                SaveSettings();
            }

            UpdatePlayButton();
        }

        private void FilterChanged(object sender, RoutedEventArgs e)
        {
            if (!uiReady) return;

            if (!restoringUi)
            {
                fltReleases = ShowReleasesCheckBox?.IsChecked ?? true;
                fltSnapshots = ShowSnapshotsCheckBox?.IsChecked ?? false;
                fltBeta = ShowBetaCheckBox?.IsChecked ?? false;
                fltAlpha = ShowAlphaCheckBox?.IsChecked ?? false;
                SaveSettings();
            }

            RefreshVersionList();
        }

        private void VersionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!uiReady) return;

            UpdatePlayButton();

            if (VersionComboBox.SelectedItem is not string name) return;

            if (!refreshingList && !IsModded
                && localVersions.TryGetValue(name, out var lv)
                && !lv.HasVanilla && lv.Loaders.Count > 0)
            {
                string target = new[] { "Forge", "Fabric", "NeoForge" }.First(l => lv.Loaders.Contains(l));
                SelectLoader(target);
                return;
            }

            bool changed = false;
            if (savedVersion != name)
            {
                savedVersion = name;
                changed = true;
            }

            if (IsVanillaInstalled(name) && lastInstalledVersion != name)
            {
                lastInstalledVersion = name;
                changed = true;
            }
            if (changed) SaveSettings();

            _ = LoadSkinAsync();
        }

        private bool IsVanillaInstalled(string name)
        {
            if (path == null) return false;
            string dir = System.IO.Path.Combine(path.BasePath, "versions", name);
            return File.Exists(System.IO.Path.Combine(dir, name + ".json"))
                && File.Exists(System.IO.Path.Combine(dir, name + ".jar"));
        }

        private string? FindLoaderVersionId(string loader, string mcVersion)
        {
            string versionsDir = System.IO.Path.Combine(path.BasePath, "versions");
            if (!Directory.Exists(versionsDir)) return null;

            string keyword = loader.ToLowerInvariant();

            foreach (string dir in Directory.GetDirectories(versionsDir))
            {
                string id = System.IO.Path.GetFileName(dir);
                string lower = id.ToLowerInvariant();

                if (!lower.Contains(keyword)) continue;
                if (loader == "Forge" && lower.Contains("neoforge")) continue;

                string jsonPath = System.IO.Path.Combine(dir, id + ".json");
                if (!File.Exists(jsonPath)) continue;

                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                    string? inherits = doc.RootElement.TryGetProperty("inheritsFrom", out var p)
                        ? p.GetString() : null;

                    if (inherits == mcVersion) return id;
                    if (inherits == null && id.Contains(mcVersion)) return id;
                }
                catch { }
            }
            return null;
        }

        private bool IsInstalled(string mcVersion)
        {
            if (!IsModded) return IsVanillaInstalled(mcVersion);
            return FindLoaderVersionId(SelectedLoader, mcVersion) != null
                && IsVanillaInstalled(mcVersion);
        }

        private void UpdatePlayButton()
        {
            if (isBusy || PlayButton == null) return;

            if (VersionComboBox.SelectedItem is string selected && FindVersionDownload(selected) is DownloadItem running)
            {
                ApplyDownloadToPlayButton(running);
                return;
            }

            PlayButtonBackground.Fill = GreenBrush;
            PlayButtonProgress.Width = 0;

            if (VersionComboBox.SelectedItem is string name)
            {
                if (IsInstalled(name))
                {
                    PlayButtonText.Text = Tr("play");
                }
                else if (!isOnline)
                {
                    PlayButtonBackground.Fill = GrayBrush;
                    PlayButtonText.Text = Tr("noInternet");
                }
                else
                {
                    PlayButtonText.Text = Tr("install");
                }
            }
            else
            {
                PlayButtonText.Text = Tr("play");
            }
        }

        private void SetBusy(bool busy)
        {
            isBusy = busy;
            VersionComboBox.IsEnabled = !busy;
            VersionTypeComboBox.IsEnabled = !busy;
            ShowReleasesCheckBox.IsEnabled = !busy;
            ShowSnapshotsCheckBox.IsEnabled = !busy;
            ShowBetaCheckBox.IsEnabled = !busy;
            ShowAlphaCheckBox.IsEnabled = !busy;
        }

        private void SetProgress(double ratio)
        {
            ratio = Math.Clamp(ratio, 0, 1);
            PlayButtonProgress.Width = PlayButton.ActualWidth * ratio;
            PlayButtonText.Text = $"{Tr(stage)} {ratio * 100:0}%";
        }

        private sealed class InstallCtx
        {
            public MinecraftLauncher Launcher = null!;
            public string BaseDir = "";
            public CancellationToken Ct;
            public bool Ranged;
            public double From, To = 1;
            public Action<double> Sink = _ => { };
            public Action<string> OnStage = _ => { };
            public Action<string> OnText = _ => { };

            public void Range(double from, double to)
            {
                if (!Ranged) return;
                From = from;
                To = to;
            }

            public void Report(double r)
            {
                r = Math.Clamp(r, 0, 1);
                Sink(Ranged ? From + (To - From) * r : r);
            }
        }

        private InstallCtx MakeLaunchCtx() => new()
        {
            Launcher = launcher,
            BaseDir = path.BasePath,
            Ct = CancellationToken.None,
            Sink = SetProgress,
            OnStage = key => stage = key,
            OnText = text => PlayButtonText.Text = text
        };

        private async Task<T> WithElapsedAsync<T>(string label, Func<Task<T>> work, InstallCtx ctx)
        {
            var sw = Stopwatch.StartNew();
            var task = Task.Run(work);

            while (!task.IsCompleted && !ctx.Ct.IsCancellationRequested)
            {
                ctx.OnText($"{label} {sw.Elapsed:m\\:ss}");
                await Task.WhenAny(task, Task.Delay(500));
            }

            if (ctx.Ct.IsCancellationRequested && !task.IsCompleted)
            {
                ctx.OnText(TrD("stopping"));
                try { await task; } catch { }
                ctx.Ct.ThrowIfCancellationRequested();
            }

            return await task;
        }

        private async void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (isBusy) return;
            if (VersionComboBox.SelectedItem is not string name) return;

            var running = FindVersionDownload(name);
            if (running != null)
            {
                if (running.State == DlState.Paused) ResumeDownload(running);
                else ShowDownloadsFlyout();
                return;
            }

            if (!IsInstalled(name))
            {
                if (!isOnline)
                {
                    SetBusy(true);
                    PlayButtonText.Text = Tr("checkingNetwork");
                    await ReloadVersionsAsync();
                    SetBusy(false);
                    UpdatePlayButton();
                    return;
                }

                StartVersionDownload(name);
            }
            else
            {
                await LaunchVersionAsync(name);
            }
        }

        private async Task RunInstallAsync(string versionId, InstallCtx ctx)
        {
            double lastRatio = 0;
            var sinceLast = Stopwatch.StartNew();
            bool finished = false;

            _ = Task.Run(async () =>
            {
                while (!finished)
                {
                    await Task.Delay(5000);
                    if (!finished && sinceLast.Elapsed.TotalSeconds > 60)
                    {
                        Log($"[Install] Нет прогресса {sinceLast.Elapsed.TotalSeconds:0} сек, версия {versionId}");
                        sinceLast.Restart();
                    }
                }
            });

            var byteProgress = new Progress<ByteProgress>(p =>
            {
                sinceLast.Restart();
                if (p.TotalBytes <= 0) return;
                double ratio = (double)p.ProgressedBytes / p.TotalBytes;
                if (ratio < lastRatio) ratio = lastRatio;
                lastRatio = ratio;
                ctx.Report(ratio);
            });

            var fileProgress = new Progress<InstallerProgressChangedEventArgs>(p =>
            {
                sinceLast.Restart();
                if (lastRatio > 0 || p.TotalTasks <= 0) return;
                ctx.Report((double)p.ProgressedTasks / p.TotalTasks);
            });

            Log($"[Install] Старт: {versionId}");
            try
            {
                await ctx.Launcher.InstallAsync(versionId, fileProgress, byteProgress, ctx.Ct);
                Log($"[Install] Готово: {versionId}");
            }
            finally
            {
                finished = true;
            }
        }

        private async Task<string> InstallFabricAsync(string mcVersion, InstallCtx ctx)
        {
            string listJson = await http.GetStringAsync(
                $"https://meta.fabricmc.net/v2/versions/loader/{mcVersion}", ctx.Ct);

            string? loaderVersion = null;
            using (var doc = JsonDocument.Parse(listJson))
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var loaderEl = el.GetProperty("loader");
                    if (loaderEl.GetProperty("stable").GetBoolean())
                    {
                        loaderVersion = loaderEl.GetProperty("version").GetString();
                        break;
                    }
                }
            }

            if (loaderVersion == null)
                throw new Exception($"Нет стабильного Fabric для {mcVersion}");

            string profileJson = await http.GetStringAsync(
                $"https://meta.fabricmc.net/v2/versions/loader/{mcVersion}/{loaderVersion}/profile/json", ctx.Ct);

            string id = $"fabric-loader-{loaderVersion}-{mcVersion}";

            string dir = System.IO.Path.Combine(ctx.BaseDir, "versions", id);
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(System.IO.Path.Combine(dir, id + ".json"), profileJson, ctx.Ct);

            return id;
        }

        private sealed class ForgeProgress
        {
            private readonly InstallCtx ctx;
            private int batch;
            private double lastDone, total = 1, fileRatio, byteRatio, sub, best;
            private bool hasBytes;

            public ForgeProgress(InstallCtx ctx) => this.ctx = ctx;

            private void Update()
            {
                double[] from = { 0.00, 0.45, 0.50 };
                double[] to = { 0.45, 0.50, 1.00 };
                int b = Math.Min(batch, 2);

                double inBatch = b == 2
                    ? (lastDone + sub) / Math.Max(1, total)
                    : (hasBytes ? byteRatio : fileRatio);

                double ratio = from[b] + (to[b] - from[b]) * Math.Clamp(inBatch, 0, 1);
                ratio = Math.Min(ratio, 0.99);
                if (ratio > best) best = ratio;

                ctx.OnStage("stage.download");
                ctx.Report(best);
            }

            public void OnFiles(InstallerProgressChangedEventArgs p)
            {
                if (p.ProgressedTasks == 0 && lastDone > 0)
                {
                    batch++;
                    byteRatio = 0;
                    hasBytes = false;
                    sub = 0;
                }
                if (p.ProgressedTasks != lastDone) sub = 0;

                lastDone = p.ProgressedTasks;
                total = p.TotalTasks;
                fileRatio = p.TotalTasks > 0 ? (double)p.ProgressedTasks / p.TotalTasks : 0;
                Update();
            }

            public void OnBytes(ByteProgress p)
            {
                if (p.TotalBytes <= 0) return;
                hasBytes = true;
                byteRatio = (double)p.ProgressedBytes / p.TotalBytes;
                Update();
            }

            public void OnRemap(int percent)
            {
                sub = percent / 100.0;
                Update();
            }
        }

        private static readonly Regex RemapRegex = new(@"Remapping jar\.\.\.\s+(\d+)%", RegexOptions.Compiled);

        private void OnForgeOutput(ForgeProgress progress, string line)
        {
            if (!line.Contains("Patching ") && !line.Contains("Reading patch") && !line.Contains("Checksum:"))
                Log("[Forge] " + line);

            var m = RemapRegex.Match(line);
            if (m.Success) progress.OnRemap(int.Parse(m.Groups[1].Value));
        }

        private async Task<string> InstallForgeAsync(string mcVersion, InstallCtx ctx)
        {
            var fp = new ForgeProgress(ctx);
            ctx.OnStage("stage.download");
            ctx.Report(0);

            var options = new ForgeInstallOptions
            {
                InstallerOutput = new Progress<string>(line => OnForgeOutput(fp, line)),
                FileProgress = new Progress<InstallerProgressChangedEventArgs>(fp.OnFiles),
                ByteProgress = new Progress<ByteProgress>(fp.OnBytes),
                CancellationToken = ctx.Ct
            };

            try
            {
                string id = await Task.Run(() => new ForgeInstaller(ctx.Launcher).Install(mcVersion, options));
                ctx.Report(1);
                return id;
            }
            catch (Exception ex) when (!ctx.Ct.IsCancellationRequested)
            {
                string? id = FindLoaderVersionId("Forge", mcVersion);
                if (id == null || !LoaderFilesComplete(id)) throw;

                Log($"[Forge] Ошибка в конце установки, но версия уже есть: {id}. {ex.Message}");
                ctx.Report(1);
                return id;
            }
        }

        private bool LoaderFilesComplete(string versionId)
        {
            try
            {
                string json = System.IO.Path.Combine(path.BasePath, "versions", versionId, versionId + ".json");
                if (!File.Exists(json)) return false;

                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(json));
                if (!doc.RootElement.TryGetProperty("libraries", out var libs)) return true;

                foreach (var lib in libs.EnumerateArray())
                {
                    if (lib.TryGetProperty("rules", out _)) continue;
                    if (!lib.TryGetProperty("downloads", out var downloads)
                        || !downloads.TryGetProperty("artifact", out var artifact)) continue;

                    string relative = ReadStr(artifact, "path");
                    if (relative == "") continue;

                    string file = System.IO.Path.Combine(path.BasePath, "libraries",
                        relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    if (!File.Exists(file))
                    {
                        Log($"[Loader] Не хватает библиотеки: {relative}");
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Log($"[Loader] Не удалось проверить файлы {versionId}: {ex.Message}");
                return true;
            }
        }

        private async Task<string> InstallLoaderAsync(string loader, string mcVersion, InstallCtx ctx)
        {
            string label = Tr("installingLoader") + " " + loader.ToUpper();
            Log($"[Loader] Установка {loader} для {mcVersion}");

            switch (loader)
            {
                case "Fabric":
                    return await WithElapsedAsync(label, () => InstallFabricAsync(mcVersion, ctx), ctx);
                case "Forge":
                    return await InstallForgeAsync(mcVersion, ctx);
                case "NeoForge":
                    return await WithElapsedAsync(label, () => new NeoForgeInstaller(ctx.Launcher).Install(mcVersion), ctx);
                default:
                    return mcVersion;
            }
        }

        private async Task<string> EnsureInstalledAsync(string mcVersion, string loader, InstallCtx ctx)
        {
            bool modded = loader != "Vanilla";

            Log($"=== Старт: {mcVersion}, загрузчик: {loader}, ваниль установлена: {IsVanillaInstalled(mcVersion)}, интернет: {isOnline}");

            if (!isOnline)
            {
                string offlineId = modded
                    ? (FindLoaderVersionId(loader, mcVersion) ?? mcVersion)
                    : mcVersion;
                Log($"Без интернета: запуск {offlineId} без проверки файлов");
                return offlineId;
            }

            string? existing = modded ? FindLoaderVersionId(loader, mcVersion) : null;
            if (existing != null && loader != "Fabric" && !LoaderFilesComplete(existing))
            {
                Log($"Файлы загрузчика {existing} не докачаны, ставим заново");
                try
                {
                    Directory.Delete(System.IO.Path.Combine(path.BasePath, "versions", existing), true);
                    existing = null;
                }
                catch (Exception ex)
                {
                    Log($"Не удалось удалить повреждённую установку {existing}: {ex.Message}");
                }
            }
            bool needVanilla = !modded || !IsVanillaInstalled(mcVersion);
            bool fabric = loader == "Fabric";

            double wVanilla = needVanilla ? (modded ? 5 : 1) : 0;
            double wLoader = modded && existing == null ? (fabric ? 1 : 5) : 0;
            double wLibs = fabric ? 4 : 0;
            double total = wVanilla + wLoader + wLibs;
            if (total <= 0) total = 1;
            double pos = 0;

            void Stage(double weight)
            {
                ctx.Range(pos / total, (pos + weight) / total);
                pos += weight;
            }

            if (needVanilla)
            {
                Stage(wVanilla);
                ctx.OnStage("stage.vanilla");
                ctx.Report(0);
                Log("Шаг 1: установка ванили");
                await RunInstallAsync(mcVersion, ctx);
                Log("Шаг 1: готово");
            }

            if (!modded) return mcVersion;

            Log($"Шаг 2: загрузчик {loader}, уже установлен: {existing ?? "нет"}");

            string versionId;
            if (existing != null)
            {
                versionId = existing;
            }
            else
            {
                Stage(wLoader);
                versionId = await InstallLoaderAsync(loader, mcVersion, ctx);
            }
            Log($"Шаг 2: готово, id = {versionId}");

            if (fabric)
            {
                Stage(wLibs);
                ctx.OnStage("stage.libs");
                ctx.Report(0);
                Log("Шаг 3: докачка библиотек Fabric");
                await RunInstallAsync(versionId, ctx);
                Log("Шаг 3: готово");
            }

            ctx.OnStage("stage.download");
            return versionId;
        }

        private async Task LaunchVersionAsync(string name)
        {
            SetBusy(true);
            PlayButtonBackground.Fill = GrayBrush;
            SetProgress(0);
            PlayButtonText.Text = Tr("checking");

            try
            {
                string versionId;
                try
                {
                    versionId = await EnsureInstalledAsync(name, SelectedLoader, MakeLaunchCtx());
                }
                catch (Exception ex) when (IsNetworkError(ex))
                {
                    Log($"Нет сети при проверке файлов, запускаем без проверки: {ex.Message}");
                    isOnline = false;
                    versionId = await EnsureInstalledAsync(name, SelectedLoader, MakeLaunchCtx());
                }
                NoteVersionInstalled(name);

                PlayButtonBackground.Fill = GreenBrush;
                PlayButtonProgress.Width = 0;
                PlayButtonText.Text = Tr("launching");
                Log($"Запуск: {versionId}, ник: {playerName}");

                var session = MSession.CreateOfflineSession(playerName);

                string? skinAgent = await PrepareSkinLaunchAsync(session);

                var launchOption = new MLaunchOption
                {
                    MaximumRamMb = ramMb,
                    Session = session
                };
                if (skinAgent != null)
                    launchOption.ExtraJvmArguments = new[] { MArgument.FromCommandLine(skinAgent) };

                System.Diagnostics.Process process;
                if (!isOnline)
                {
                    process = await offlineLauncher.BuildProcessAsync(versionId, launchOption);
                }
                else
                {
                    try
                    {
                        process = await launcher.BuildProcessAsync(versionId, launchOption);
                    }
                    catch (Exception ex) when (IsNetworkError(ex))
                    {
                        Log($"Нет сети при сборке запуска, используем локальные файлы: {ex.Message}");
                        isOnline = false;
                        process = await offlineLauncher.BuildProcessAsync(versionId, launchOption);
                    }
                }

                Log($"[Launch] Java: {process.StartInfo.FileName}");
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.CreateNoWindow = true;
                process.EnableRaisingEvents = true;
                process.OutputDataReceived += (_, e) => { if (e.Data != null) Log("[MC] " + e.Data); };
                process.ErrorDataReceived += (_, e) => { if (e.Data != null) Log("[MC!] " + e.Data); };
                process.Exited += (_, _) => Log($"[Launch] Процесс завершился, код {process.ExitCode}");

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                await Task.Delay(3000);
                if (process.HasExited)
                {
                    PlayButtonText.Text = Tr("gameClosed");
                    await Task.Delay(2000);
                }
            }
            catch (Exception ex)
            {
                Log($"Ошибка запуска: {ex}");
                PlayButtonText.Text = Tr("error");
                await Task.Delay(1500);
            }
            finally
            {
                stage = "stage.download";
                SetBusy(false);
                UpdatePlayButton();
            }
        }
    }
}