using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using CmlLib.Core.VersionMetadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private bool isOnline = true;
        private bool versionsLoaded;
        private bool refreshingList;
        private bool reloadingVersions;

        private sealed class LocalVersion
        {
            public string Name = "";
            public bool HasVanilla;
            public string Type = "release";
            public DateTimeOffset Released = DateTimeOffset.MinValue;
            public HashSet<string> Loaders = new();
        }

        private Dictionary<string, LocalVersion> localVersions = new();

        private static async Task<bool> CheckInternetAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var resp = await http.GetAsync(
                    "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json",
                    HttpCompletionOption.ResponseHeadersRead, cts.Token);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsNetworkError(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is HttpRequestException || e is System.Net.Sockets.SocketException
                    || e is TaskCanceledException || e is TimeoutException)
                    return true;
            }
            return false;
        }

        private async Task ReloadVersionsAsync()
        {
            if (reloadingVersions) return;
            reloadingVersions = true;

            try
            {
                bool online = await CheckInternetAsync();
                var loaded = new List<IVersionMetadata>();

                if (online)
                {
                    try
                    {
                        loaded = (await launcher.GetAllVersionsAsync()).ToList();
                    }
                    catch (Exception ex)
                    {
                        Log($"Ошибка загрузки версий: {ex.Message}");
                        online = false;
                    }
                }

                isOnline = online;
                allVersions = loaded;
                versionsLoaded = true;

                Log($"Версии: интернет {(isOnline ? "есть" : "нет")}, в списке Mojang {allVersions.Count}");
                RefreshVersionList();
            }
            finally
            {
                reloadingVersions = false;
            }
        }

        private void StartNetworkWatcher()
        {
            NetworkChange.NetworkAvailabilityChanged += (_, e) =>
            {
                DispatcherQueue.TryEnqueue(async () =>
                {
                    if (!uiReady || !versionsLoaded) return;

                    if (e.IsAvailable)
                    {
                        if (!isOnline) await ReloadVersionsAsync();
                    }
                    else if (isOnline && !isBusy)
                    {
                        isOnline = false;
                        RefreshVersionList();
                    }
                });
            };
        }

        private static string? DetectLoader(string id)
        {
            string l = id.ToLowerInvariant();
            if (l.Contains("neoforge")) return "NeoForge";
            if (l.Contains("forge")) return "Forge";
            if (l.Contains("fabric")) return "Fabric";
            return null;
        }

        private static string? GuessMcVersion(string id)
        {
            var m = Regex.Match(id, @"(?<![\d.])1\.\d{1,2}(\.\d{1,2})?(?![\d.])");
            return m.Success ? m.Value : null;
        }

        private void ScanLocalVersions()
        {
            var result = new Dictionary<string, LocalVersion>();
            string dir = System.IO.Path.Combine(path.BasePath, "versions");

            if (!Directory.Exists(dir))
            {
                localVersions = result;
                return;
            }

            LocalVersion Get(string mc)
            {
                if (!result.TryGetValue(mc, out var lv))
                    result[mc] = lv = new LocalVersion { Name = mc };
                return lv;
            }

            foreach (string d in Directory.GetDirectories(dir))
            {
                string id = System.IO.Path.GetFileName(d);
                string jsonPath = System.IO.Path.Combine(d, id + ".json");
                if (!File.Exists(jsonPath)) continue;

                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                    var root = doc.RootElement;

                    string? inherits = root.TryGetProperty("inheritsFrom", out var ih) ? ih.GetString() : null;
                    string type = (root.TryGetProperty("type", out var tp) ? tp.GetString() : null) ?? "release";
                    DateTimeOffset released =
                        root.TryGetProperty("releaseTime", out var rt)
                        && DateTimeOffset.TryParse(rt.GetString(), out var parsed)
                            ? parsed
                            : File.GetLastWriteTimeUtc(jsonPath);

                    string? loader = DetectLoader(id);
                    if (loader != null)
                    {
                        string? mc = inherits ?? GuessMcVersion(id);
                        if (mc == null) continue;

                        var lv = Get(mc);
                        lv.Loaders.Add(loader);
                        if (!lv.HasVanilla && lv.Released == DateTimeOffset.MinValue)
                        {
                            lv.Type = type.ToLowerInvariant();
                            lv.Released = released;
                        }
                        continue;
                    }

                    if (inherits != null) continue;

                    var v = Get(id);
                    v.HasVanilla = File.Exists(System.IO.Path.Combine(d, id + ".jar"));
                    v.Type = type.ToLowerInvariant();
                    v.Released = released;
                }
                catch (Exception ex)
                {
                    Log($"[Scan] {id}: {ex.Message}");
                }
            }

            localVersions = result;
        }

        private void SelectLoader(string loader)
        {
            foreach (var item in VersionTypeComboBox.Items)
            {
                if (item is ComboBoxItem cbi && cbi.Content?.ToString() == loader)
                {
                    VersionTypeComboBox.SelectedItem = cbi;
                    return;
                }
            }
        }
    }
}