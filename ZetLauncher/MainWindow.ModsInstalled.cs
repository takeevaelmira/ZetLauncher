using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private sealed class InstalledMod
        {
            public string ProjectId = "";
            public string Type = "mod";
            public string Title = "";
            public string FileName = "";
            public string VersionId = "";
            public List<string> Loaders = new();
            public List<string> GameVersions = new();
        }

        private List<InstalledMod> installedMods = new();
        private readonly Dictionary<string, List<Button>> modButtons = new();
        private readonly Dictionary<string, string> modTitleCache = new();
        private readonly HashSet<string> modScannedFiles = new();
        private bool syncingInstalled;

        private string? modsRootOverride;
        private string ModsRoot => modsRootOverride ?? path.BasePath;

        private static string RegistryFile(string root) => System.IO.Path.Combine(root, "zet_installed_mods.json");

        private static string SubDirOf(string root, string type)
        {
            string sub = type switch { "resourcepack" => "resourcepacks", "shader" => "shaderpacks", _ => "mods" };
            return System.IO.Path.Combine(root, sub);
        }

        private static string DisabledDirOf(string root) => System.IO.Path.Combine(root, "mods_disabled");

        private static bool ModAliveIn(string root, InstalledMod m) =>
            File.Exists(System.IO.Path.Combine(SubDirOf(root, m.Type), m.FileName))
            || (m.Type == "mod" && File.Exists(System.IO.Path.Combine(DisabledDirOf(root), m.FileName)));

        private string ModsDirPath(string type) => SubDirOf(ModsRoot, type);

        private bool ModAlive(InstalledMod m) => ModAliveIn(ModsRoot, m);

        private static string ReadStr(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static List<string> ReadStrList(JsonElement e, string name)
        {
            var list = new List<string>();
            if (e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array)
                foreach (var x in a.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String && x.GetString() is string s) list.Add(s);
            return list;
        }

        private List<InstalledMod> ReadRegistry(string root)
        {
            var result = new List<InstalledMod>();

            try
            {
                string file = RegistryFile(root);
                if (!File.Exists(file)) return result;

                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    var m = new InstalledMod
                    {
                        ProjectId = ReadStr(e, "projectId"),
                        Type = ReadStr(e, "type"),
                        Title = ReadStr(e, "title"),
                        FileName = ReadStr(e, "fileName"),
                        VersionId = ReadStr(e, "versionId"),
                        Loaders = ReadStrList(e, "loaders"),
                        GameVersions = ReadStrList(e, "gameVersions")
                    };
                    if (m.ProjectId != "" && m.FileName != "" && ModAliveIn(root, m)) result.Add(m);
                }
            }
            catch (Exception ex)
            {
                Log($"[Mods] Не удалось прочитать список установленных ({root}): {ex.Message}");
            }

            return result;
        }

        private void WriteRegistry(string root, List<InstalledMod> list)
        {
            try
            {
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    w.WriteStartArray();
                    foreach (var m in list)
                    {
                        w.WriteStartObject();
                        w.WriteString("projectId", m.ProjectId);
                        w.WriteString("type", m.Type);
                        w.WriteString("title", m.Title);
                        w.WriteString("fileName", m.FileName);
                        w.WriteString("versionId", m.VersionId);
                        w.WriteStartArray("loaders");
                        foreach (string l in m.Loaders) w.WriteStringValue(l);
                        w.WriteEndArray();
                        w.WriteStartArray("gameVersions");
                        foreach (string g in m.GameVersions) w.WriteStringValue(g);
                        w.WriteEndArray();
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }

                Directory.CreateDirectory(root);
                File.WriteAllBytes(RegistryFile(root), ms.ToArray());
            }
            catch (Exception ex)
            {
                Log($"[Mods] Не удалось сохранить список установленных ({root}): {ex.Message}");
            }
        }

        private void LoadInstalledMods() => installedMods = ReadRegistry(ModsRoot);

        private void SaveInstalledMods()
        {
            installedMods.RemoveAll(m => !ModAlive(m));
            WriteRegistry(ModsRoot, installedMods);
        }

        private void UpdateRegistry(string root, Action<List<InstalledMod>> mutate)
        {
            if (SamePath(root, ModsRoot))
            {
                mutate(installedMods);
                SaveInstalledMods();
                return;
            }

            var list = ReadRegistry(root);
            mutate(list);
            WriteRegistry(root, list);
        }

        private void RegisterInstalledIn(string root, ModVer v, string fileName, string title, string type) =>
            UpdateRegistry(root, list =>
            {
                list.RemoveAll(m => m.Type == type
                    && string.Equals(m.FileName, fileName, StringComparison.OrdinalIgnoreCase));

                list.Add(new InstalledMod
                {
                    ProjectId = v.ProjectId,
                    Type = type,
                    Title = title,
                    FileName = fileName,
                    VersionId = v.Id,
                    Loaders = new List<string>(v.Loaders),
                    GameVersions = new List<string>(v.GameVersions)
                });
            });

        private void RegisterInstalled(ModVer v, string fileName, string title, string type)
        {
            installedMods.RemoveAll(m => m.Type == type
                && string.Equals(m.FileName, fileName, StringComparison.OrdinalIgnoreCase));

            installedMods.Add(new InstalledMod
            {
                ProjectId = v.ProjectId,
                Type = type,
                Title = title,
                FileName = fileName,
                VersionId = v.Id,
                Loaders = new List<string>(v.Loaders),
                GameVersions = new List<string>(v.GameVersions)
            });
        }

        private static bool ModListMatches(List<string> list, string value) =>
            list.Count == 0 || value == "" || list.Contains(value, StringComparer.OrdinalIgnoreCase);

        private List<InstalledMod> InstalledFor(string projectId) =>
            installedMods.Where(m => m.ProjectId == projectId && ModAlive(m)).ToList();

        private bool IsModInstalled(string projectId) =>
            installedMods.Any(m => m.ProjectId == projectId && ModAlive(m));

        private bool IsInstalledFor(string projectId, string loader, string mc) =>
            installedMods.Any(m => m.ProjectId == projectId && ModAlive(m)
                && ModListMatches(m.Loaders, loader) && ModListMatches(m.GameVersions, mc));

        private List<(string Loader, string Mc)> GetFreePairs(string projectId, List<ModVer> versions)
        {
            var entries = InstalledFor(projectId);
            var pairs = new HashSet<(string Loader, string Mc)>();

            foreach (var v in versions)
            {
                var loaders = v.Loaders.Count > 0 ? v.Loaders : new List<string> { "" };
                var games = v.GameVersions.Count > 0 ? v.GameVersions : new List<string> { "" };
                foreach (string l in loaders)
                    foreach (string g in games)
                        pairs.Add((l, g));
            }

            return pairs
                .Where(p => !entries.Any(e => ModListMatches(e.Loaders, p.Loader) && ModListMatches(e.GameVersions, p.Mc)))
                .ToList();
        }

        private static string DescribeInstalledMods(List<InstalledMod> list) =>
            string.Join("; ", list.Select(m =>
            {
                string loaders = string.Join("/", m.Loaders);
                var games = m.GameVersions.OrderByDescending(McVersionKey).ToList();
                string versions = string.Join(", ", games.Take(6)) + (games.Count > 6 ? "…" : "");
                return (loaders + " " + versions).Trim();
            }));

        private static Version McVersionKey(string v)
        {
            var m = Regex.Match(v ?? "", @"^\d+(\.\d+){1,2}");
            return m.Success && Version.TryParse(m.Value, out var r) ? r : new Version(0, 0);
        }

        private void TrackModButton(string projectId, Button button)
        {
            if (!modButtons.TryGetValue(projectId, out var list))
                modButtons[projectId] = list = new List<Button>();
            list.Add(button);
            ApplyInstalledState(projectId, button);
        }

        private void ApplyInstalledState(string projectId, Button button)
        {
            bool downloading = IsProjectDownloading(projectId);
            bool installed = IsModInstalled(projectId);

            button.Content = downloading ? "⬇ " + TrM("downloadingBtn")
                           : installed ? "✓ " + TrM("installedBtn")
                           : TrM("download");
            button.Opacity = downloading || installed ? 0.75 : 1;
            ToolTipService.SetToolTip(button,
                downloading ? TrD("alreadyDl") : installed ? TrM("installedHint") : null);

            if (button.Tag is Button del)
                del.Visibility = installed && !downloading ? Visibility.Visible : Visibility.Collapsed;
        }

        private Button MakeDeleteButton(ModHit hit)
        {
            var b = MakeButton(TrM("delete"), accent: false);
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Visibility = Visibility.Collapsed;

            b.Resources["ButtonForeground"] = RedBrush;
            b.Resources["ButtonForegroundPointerOver"] = RedBrush;
            b.Resources["ButtonForegroundPressed"] = RedBrush;

            b.Click += async (_, _) => await DeleteInstalledModAsync(hit);
            return b;
        }

        private async Task DeleteInstalledModAsync(ModHit hit)
        {
            if (modsBusy) { modsStatus.Text = TrM("busy"); return; }

            var entries = InstalledFor(hit.Id);
            if (entries.Count == 0)
            {
                RefreshInstalledButtons();
                return;
            }

            var panel = new StackPanel { Spacing = 6, Width = 380 };
            panel.Children.Add(new TextBlock { Text = TrM("deleteText"), TextWrapping = TextWrapping.Wrap });
            foreach (var e in entries)
                panel.Children.Add(new TextBlock { Text = "• " + e.FileName, Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock
            {
                Text = TrM("deleteNote"),
                Foreground = MutedBrush,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = string.Format(TrM("deleteTitle"), hit.Title),
                Content = panel,
                PrimaryButtonText = TrM("delete"),
                CloseButtonText = TrM("cancel"),
                DefaultButton = ContentDialogButton.Close
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var files = entries.Select(e => System.IO.Path.Combine(ModsDirPath(e.Type), e.FileName)).ToList();
            files.AddRange(entries.Where(e => e.Type == "mod").Select(e => System.IO.Path.Combine(DisabledDirOf(ModsRoot), e.FileName)));
            var failed = new List<string>();

            await Task.Run(() =>
            {
                foreach (string f in files)
                {
                    try
                    {
                        if (File.Exists(f)) File.Delete(f);
                        if (File.Exists(f + ".part")) File.Delete(f + ".part");
                    }
                    catch (Exception ex)
                    {
                        Log($"[Mods] Не удалось удалить {f}: {ex.Message}");
                        failed.Add(System.IO.Path.GetFileName(f) + ": " + ex.Message);
                    }
                }
            });

            installedMods.RemoveAll(m => m.ProjectId == hit.Id && !ModAlive(m));
            SaveInstalledMods();
            RefreshInstalledButtons();

            modsStatus.Text = failed.Count > 0
                ? string.Format(TrM("failed"), string.Join("; ", failed))
                : string.Format(TrM("deletedOk"), hit.Title);
        }

        private void RefreshInstalledButtons()
        {
            foreach (var kv in modButtons)
                foreach (var b in kv.Value)
                    ApplyInstalledState(kv.Key, b);
        }

        private async Task SyncInstalledAndRefreshAsync()
        {
            await SyncInstalledFromDiskAsync();
            if (modsOverlay != null) RefreshInstalledButtons();
        }

        private sealed record JarInfo(string Loader, string Id, string Name, string Version, string Authors, string Description);

        private sealed class ManagedMod
        {
            public string FileName = "";
            public string FullPath = "";
            public string Root = "";
            public string BuildName = "";
            public bool Enabled;
            public long Size;
            public DateTime Modified;
            public InstalledMod? Info;
            public JarInfo? Jar;

            public string Title =>
                !string.IsNullOrWhiteSpace(Info?.Title) ? Info!.Title
                : !string.IsNullOrWhiteSpace(Jar?.Name) ? Jar!.Name
                : System.IO.Path.GetFileNameWithoutExtension(FileName);
        }

        private sealed class ManagerColumn
        {
            public ModsTarget Target = null!;
            public StackPanel List = null!;
            public TextBlock Summary = null!;
            public List<ManagedMod> Mods = new();
        }

        private Grid? modsManagerOverlay;
        private TextBlock modsManagerStatus = null!;
        private readonly List<ManagerColumn> managerColumns = new();

        private async Task ShowModsManagerAsync()
        {
            if (modsManagerOverlay != null) return;

            BuildModsManagerOverlay();
            RootGrid.Children.Add(modsManagerOverlay!);
            await RefreshModsManagerAsync();
        }

        private void CloseModsManager()
        {
            if (modsManagerOverlay != null) RootGrid.Children.Remove(modsManagerOverlay);
            modsManagerOverlay = null;
            managerColumns.Clear();
        }

        private void BuildModsManagerOverlay()
        {
            bool light = IsLightTheme;
            var bg = new SolidColorBrush(light ? Color.FromArgb(255, 244, 244, 247) : Color.FromArgb(255, 19, 19, 22));
            var panelBrush = new SolidColorBrush(light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 30, 30, 36));
            var text = new SolidColorBrush(light ? Color.FromArgb(255, 24, 24, 27) : Colors.White);

            modsManagerOverlay = new Grid
            {
                Background = bg,
                RequestedTheme = DialogTheme,
                Padding = new Thickness(24, 20, 24, 20)
            };
            modsManagerOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            modsManagerOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            modsManagerOverlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            modsManagerOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = TrM("mgrTitle"),
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = text,
                VerticalAlignment = VerticalAlignment.Center
            });
            var close = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 14 }, Width = 44, Height = 38 };
            close.Click += (_, _) => CloseModsManager();
            Grid.SetColumn(close, 1);
            header.Children.Add(close);
            Grid.SetRow(header, 0);
            modsManagerOverlay.Children.Add(header);

            var note = new TextBlock
            {
                Text = TrM("mgrNote"),
                Foreground = MutedBrush,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetRow(note, 1);
            modsManagerOverlay.Children.Add(note);

            managerColumns.Clear();
            var targets = AllTargets();
            bool scrollSideways = targets.Count > 3;

            var columns = new Grid { ColumnSpacing = 12 };
            for (int i = 0; i < targets.Count; i++)
            {
                columns.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = scrollSideways ? new GridLength(390) : new GridLength(1, GridUnitType.Star)
                });

                var col = new ManagerColumn { Target = targets[i] };
                managerColumns.Add(col);

                var colGrid = new Grid { RowSpacing = 10 };
                colGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                colGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                var head = new StackPanel { Spacing = 2 };
                if (targets.Count > 1)
                {
                    head.Children.Add(new TextBlock
                    {
                        Text = targets[i].Name,
                        FontSize = 18,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = text,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    string sub = targets[i].McVersion != ""
                        ? string.Format(TrB("mgrBuildVersion"), targets[i].McVersion)
                        : (targets[i].IsMain ? "" : TrB("mgrNoVersion"));
                    if (SamePath(targets[i].Root, path.BasePath))
                        sub += (sub == "" ? "" : " · ") + TrB("mgrActive");
                    if (sub != "")
                        head.Children.Add(new TextBlock { Text = sub, Foreground = MutedBrush, FontSize = 12 });
                }

                col.Summary = new TextBlock { Foreground = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
                head.Children.Add(col.Summary);

                var target = targets[i];
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };

                var download = MakeButton(TrB("mgrDownload"), accent: false);
                download.HorizontalAlignment = HorizontalAlignment.Left;
                download.Padding = new Thickness(12, 6, 12, 6);
                download.Click += async (_, _) => await OpenModsCatalogAsync(target.Root, target.McVersion);
                actions.Children.Add(download);

                if (!target.IsMain)
                {
                    var remove = MakeButton(TrB("deleteBuild"), accent: false);
                    remove.HorizontalAlignment = HorizontalAlignment.Left;
                    remove.Padding = new Thickness(12, 6, 12, 6);
                    remove.Resources["ButtonForeground"] = RedBrush;
                    remove.Resources["ButtonForegroundPointerOver"] = RedBrush;
                    remove.Resources["ButtonForegroundPressed"] = RedBrush;
                    remove.Click += async (_, _) =>
                    {
                        var build = builds.FirstOrDefault(b => SamePath(NormalizeDir(b.Dir), target.Root));
                        if (build == null || !await DeleteBuildAsync(build)) return;

                        await OpenModsCatalogAsync(null, null);
                        await ShowModsManagerAsync();
                    };
                    actions.Children.Add(remove);
                }

                head.Children.Add(actions);

                Grid.SetRow(head, 0);
                colGrid.Children.Add(head);

                col.List = new StackPanel { Spacing = 8 };
                var scroll = new ScrollViewer
                {
                    Content = col.List,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Padding = new Thickness(0, 0, 8, 0)
                };
                Grid.SetRow(scroll, 1);
                colGrid.Children.Add(scroll);

                var frame = new Border
                {
                    Background = panelBrush,
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14),
                    Child = colGrid
                };
                Grid.SetColumn(frame, i);
                columns.Children.Add(frame);
            }

            FrameworkElement body = columns;
            if (scrollSideways)
            {
                body = new ScrollViewer
                {
                    Content = columns,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollMode = ScrollMode.Enabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollMode = ScrollMode.Disabled
                };
            }
            Grid.SetRow(body, 2);
            modsManagerOverlay.Children.Add(body);

            modsManagerStatus = new TextBlock
            {
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            };
            Grid.SetRow(modsManagerStatus, 3);
            modsManagerOverlay.Children.Add(modsManagerStatus);
        }

        private async Task RefreshModsManagerAsync()
        {
            if (modsManagerOverlay == null) return;

            modsManagerStatus.Text = TrM("mgrScanning");

            var columnsNow = managerColumns.ToList();
            var scans = await Task.WhenAll(columnsNow.Select(c =>
            {
                var t = c.Target;
                return Task.Run(() => ScanManagedMods(t));
            }));
            if (modsManagerOverlay == null) return;

            for (int i = 0; i < columnsNow.Count; i++)
            {
                var col = columnsNow[i];
                col.Mods = scans[i];
                col.List.Children.Clear();

                foreach (var m in col.Mods) col.List.Children.Add(BuildManagedModCard(col, m));
                if (col.Mods.Count == 0)
                    col.List.Children.Add(new TextBlock { Text = TrM("mgrEmpty"), Foreground = MutedBrush });

                UpdateColumnSummary(col);
            }

            modsManagerStatus.Text = "";
        }

        private void UpdateColumnSummary(ManagerColumn col)
        {
            int on = col.Mods.Count(m => m.Enabled);
            col.Summary.Text = string.Format(TrM("mgrSummary"), on, col.Mods.Count - on);
        }

        private List<ManagedMod> ScanManagedMods(ModsTarget target)
        {
            var infos = ReadRegistry(target.Root).Where(i => i.Type == "mod").ToList();
            var result = new List<ManagedMod>();

            void Scan(string dir, bool enabled)
            {
                if (!Directory.Exists(dir)) return;

                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    if (!file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;

                    var fi = new FileInfo(file);
                    result.Add(new ManagedMod
                    {
                        FileName = fi.Name,
                        FullPath = file,
                        Root = target.Root,
                        BuildName = target.Name,
                        Enabled = enabled,
                        Size = fi.Length,
                        Modified = fi.LastWriteTime,
                        Info = infos.FirstOrDefault(i => string.Equals(i.FileName, fi.Name, StringComparison.OrdinalIgnoreCase)),
                        Jar = ReadJarInfo(file)
                    });
                }
            }

            Scan(SubDirOf(target.Root, "mod"), true);
            Scan(DisabledDirOf(target.Root), false);
            return result.OrderBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private UIElement BuildManagedModCard(ManagerColumn col, ManagedMod m)
        {
            bool light = IsLightTheme;
            var cardBrush = new SolidColorBrush(light ? Color.FromArgb(255, 244, 244, 247) : Color.FromArgb(255, 42, 42, 48));

            var card = new Border
            {
                Background = cardBrush,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var toggle = new ToggleSwitch
            {
                IsOn = m.Enabled,
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center
            };
            toggle.Resources["ToggleSwitchFillOn"] = GreenBrush;
            toggle.Resources["ToggleSwitchFillOnPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 14, 165, 115));
            toggle.Resources["ToggleSwitchFillOnPressed"] = new SolidColorBrush(Color.FromArgb(255, 12, 143, 100));
            grid.Children.Add(toggle);

            var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = m.Title, FontWeight = FontWeights.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis };
            var file = new TextBlock { Text = m.FileName, Foreground = MutedBrush, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            var state = new TextBlock { FontSize = 12 };
            texts.Children.Add(title);
            texts.Children.Add(file);
            texts.Children.Add(state);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            void UpdateState()
            {
                state.Text = m.Enabled ? TrM("mgrEnabled") : TrM("mgrDisabled");
                state.Foreground = m.Enabled ? GreenBrush : MutedBrush;
                title.Opacity = file.Opacity = m.Enabled ? 1 : 0.6;
            }
            UpdateState();

            bool reverting = false;
            toggle.Toggled += async (_, _) =>
            {
                if (reverting) return;

                bool want = toggle.IsOn;
                if (await SetModEnabledAsync(m, want))
                {
                    UpdateState();
                    UpdateColumnSummary(col);
                }
                else
                {
                    reverting = true;
                    toggle.IsOn = !want;
                    reverting = false;
                }
            };

            Button Small(string label)
            {
                var b = MakeButton(label, accent: false);
                b.HorizontalAlignment = HorizontalAlignment.Left;
                b.Padding = new Thickness(12, 6, 12, 6);
                return b;
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

            var details = Small(TrM("mgrDetails"));
            details.Click += async (_, _) => await ShowModDetailsAsync(m);
            buttons.Children.Add(details);

            var others = managerColumns.Where(c => c != col).Select(c => c.Target).ToList();
            if (others.Count > 0)
            {
                var move = Small(TrB("mgrMove"));
                var flyout = new MenuFlyout();
                foreach (var t in others)
                {
                    var to = t;
                    var moveItem = new MenuFlyoutItem { Text = string.Format(TrB("mgrMoveTo"), to.Name) };
                    moveItem.Click += async (_, _) => await TransferModAsync(m, to, copy: false);
                    flyout.Items.Add(moveItem);

                    var copyItem = new MenuFlyoutItem { Text = string.Format(TrB("mgrCopyTo"), to.Name) };
                    copyItem.Click += async (_, _) => await TransferModAsync(m, to, copy: true);
                    flyout.Items.Add(copyItem);
                }
                move.Flyout = flyout;
                buttons.Children.Add(move);
            }

            var delete = Small(TrM("delete"));
            delete.Resources["ButtonForeground"] = RedBrush;
            delete.Resources["ButtonForegroundPointerOver"] = RedBrush;
            delete.Resources["ButtonForegroundPressed"] = RedBrush;
            delete.Click += async (_, _) => await DeleteManagedModAsync(col, m, card);
            buttons.Children.Add(delete);

            Grid.SetRow(buttons, 1);
            Grid.SetColumnSpan(buttons, 2);
            grid.Children.Add(buttons);

            card.Child = grid;
            return card;
        }

        private async Task<bool> SetModEnabledAsync(ManagedMod m, bool enable)
        {
            if (modsBusy) { modsManagerStatus.Text = TrM("busy"); return false; }

            string toDir = enable ? SubDirOf(m.Root, "mod") : DisabledDirOf(m.Root);
            string to = System.IO.Path.Combine(toDir, m.FileName);

            if (File.Exists(to))
            {
                modsManagerStatus.Text = string.Format(TrM("mgrExists"), m.FileName);
                return false;
            }

            try
            {
                string from = m.FullPath;
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(toDir);
                    File.Move(from, to);
                });
            }
            catch (Exception ex)
            {
                Log($"[Mods] Не удалось переместить {m.FileName}: {ex.Message}");
                if (modsManagerOverlay != null)
                    modsManagerStatus.Text = string.Format(TrM("failed"), ex.Message) + " " + TrM("mgrLocked");
                return false;
            }

            m.FullPath = to;
            m.Enabled = enable;
            if (modsManagerOverlay != null)
                modsManagerStatus.Text = string.Format(TrM(enable ? "mgrEnabledOk" : "mgrDisabledOk"), m.Title);
            return true;
        }

        private async Task TransferModAsync(ManagedMod m, ModsTarget to, bool copy)
        {
            if (modsBusy) { modsManagerStatus.Text = TrM("busy"); return; }

            string enabledDir = SubDirOf(to.Root, "mod");
            string disabledDir = DisabledDirOf(to.Root);
            string toDir = m.Enabled ? enabledDir : disabledDir;
            string dest = System.IO.Path.Combine(toDir, m.FileName);

            if (File.Exists(System.IO.Path.Combine(enabledDir, m.FileName))
                || File.Exists(System.IO.Path.Combine(disabledDir, m.FileName)))
            {
                modsManagerStatus.Text = string.Format(TrM("mgrExists"), m.FileName);
                return;
            }

            try
            {
                string from = m.FullPath;
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(toDir);
                    if (copy) File.Copy(from, dest);
                    else File.Move(from, dest);
                });
            }
            catch (Exception ex)
            {
                Log($"[Mods] Не удалось перенести {m.FileName}: {ex.Message}");
                if (modsManagerOverlay != null)
                    modsManagerStatus.Text = string.Format(TrM("failed"), ex.Message) + " " + TrM("mgrLocked");
                return;
            }

            if (m.Info != null)
            {
                var info = m.Info;
                UpdateRegistry(to.Root, list =>
                {
                    list.RemoveAll(x => x.Type == "mod"
                        && string.Equals(x.FileName, info.FileName, StringComparison.OrdinalIgnoreCase));
                    list.Add(new InstalledMod
                    {
                        ProjectId = info.ProjectId,
                        Type = "mod",
                        Title = info.Title,
                        FileName = info.FileName,
                        VersionId = info.VersionId,
                        Loaders = new List<string>(info.Loaders),
                        GameVersions = new List<string>(info.GameVersions)
                    });
                });
            }

            if (!copy) UpdateRegistry(m.Root, _ => { });

            if (modsOverlay != null) RefreshInstalledButtons();

            string message = string.Format(TrB(copy ? "mgrCopied" : "mgrMoved"), m.Title, to.Name);

            if (m.Info is { GameVersions.Count: > 0 } && to.McVersion != ""
                && !m.Info.GameVersions.Contains(to.McVersion, StringComparer.OrdinalIgnoreCase))
            {
                var games = m.Info.GameVersions.OrderByDescending(McVersionKey).Take(4);
                message += " " + string.Format(TrB("mgrVersionWarn"), string.Join(", ", games), to.Name, to.McVersion);
            }

            await RefreshModsManagerAsync();
            if (modsManagerOverlay != null) modsManagerStatus.Text = message;
        }

        private async Task DeleteManagedModAsync(ManagerColumn col, ManagedMod m, UIElement card)
        {
            if (modsBusy) { modsManagerStatus.Text = TrM("busy"); return; }

            var panel = new StackPanel { Spacing = 6, Width = 380 };
            panel.Children.Add(new TextBlock { Text = m.FileName, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock
            {
                Text = TrM("mgrDeleteNote"),
                Foreground = MutedBrush,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = string.Format(TrM("deleteTitle"), m.Title),
                Content = panel,
                PrimaryButtonText = TrM("delete"),
                CloseButtonText = TrM("cancel"),
                DefaultButton = ContentDialogButton.Close
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            try
            {
                string f = m.FullPath;
                await Task.Run(() =>
                {
                    if (File.Exists(f)) File.Delete(f);
                    if (File.Exists(f + ".part")) File.Delete(f + ".part");
                });
            }
            catch (Exception ex)
            {
                Log($"[Mods] Не удалось удалить {m.FileName}: {ex.Message}");
                if (modsManagerOverlay != null)
                    modsManagerStatus.Text = string.Format(TrM("failed"), ex.Message) + " " + TrM("mgrLocked");
                return;
            }

            UpdateRegistry(m.Root, list => list.RemoveAll(x => x.Type == "mod"
                && string.Equals(x.FileName, m.FileName, StringComparison.OrdinalIgnoreCase)));
            if (modsOverlay != null && SamePath(m.Root, ModsRoot)) RefreshInstalledButtons();

            if (modsManagerOverlay == null) return;
            col.Mods.Remove(m);
            col.List.Children.Remove(card);
            UpdateColumnSummary(col);
            modsManagerStatus.Text = string.Format(TrM("deletedOk"), m.Title);
        }

        private static string FormatFileSize(long bytes)
        {
            bool en = langSetting == "en";
            if (bytes >= 1024 * 1024) return $"{bytes / 1048576.0:0.#} " + (en ? "MB" : "МБ");
            return $"{Math.Max(1, bytes / 1024)} " + (en ? "KB" : "КБ");
        }

        private async Task ShowModDetailsAsync(ManagedMod m)
        {
            var rows = new StackPanel { Spacing = 10, Width = 420 };

            void Row(string label, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var row = new StackPanel { Spacing = 1 };
                row.Children.Add(new TextBlock { Text = label, Foreground = MutedBrush, FontSize = 12 });
                row.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                rows.Children.Add(row);
            }

            if (managerColumns.Count > 1) Row(TrB("mgrBuild"), m.BuildName);
            Row(TrM("mgrState"), m.Enabled ? TrM("mgrEnabled") : TrM("mgrDisabled") + " (" + DisabledDirOf(m.Root) + ")");
            Row(TrM("mgrFile"), m.FileName);
            Row(TrM("mgrSize"), FormatFileSize(m.Size));
            Row(TrM("mgrModified"), m.Modified.ToString("g"));
            Row(TrM("mgrPath"), m.FullPath);

            if (m.Jar != null)
            {
                Row(TrM("mgrLoader"), m.Jar.Loader);
                Row(TrM("mgrModId"), m.Jar.Id);
                Row(TrM("mgrVersion"), m.Jar.Version);
                Row(TrM("mgrAuthors"), m.Jar.Authors);
                Row(TrM("mgrDescription"), m.Jar.Description);
            }

            if (m.Info != null)
            {
                Row(TrM("mgrLoaders"), string.Join(", ", m.Info.Loaders));
                var games = m.Info.GameVersions.OrderByDescending(McVersionKey).ToList();
                Row(TrM("mgrGameVersions"), string.Join(", ", games.Take(12)) + (games.Count > 12 ? "…" : ""));
            }

            string? projectId = m.Info?.ProjectId;
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = m.Title,
                Content = new ScrollViewer { Content = rows, MaxHeight = 440 },
                CloseButtonText = TrM("close"),
                SecondaryButtonText = string.IsNullOrEmpty(projectId) ? "" : TrM("mgrOpenModrinth")
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Secondary && !string.IsNullOrEmpty(projectId))
            {
                try { await Windows.System.Launcher.LaunchUriAsync(new Uri("https://modrinth.com/project/" + projectId)); }
                catch (Exception ex) { Log($"[Mods] Не удалось открыть Modrinth: {ex.Message}"); }
            }
        }

        private static JarInfo? ReadJarInfo(string file)
        {
            try
            {
                using var zip = ZipFile.OpenRead(file);
                var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

                var fabric = zip.GetEntry("fabric.mod.json");
                if (fabric != null)
                {
                    using var stream = fabric.Open();
                    using var doc = JsonDocument.Parse(stream, options);
                    var r = doc.RootElement;

                    var authors = new List<string>();
                    if (r.TryGetProperty("authors", out var a) && a.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var x in a.EnumerateArray())
                        {
                            string? name = x.ValueKind == JsonValueKind.String ? x.GetString()
                                         : x.ValueKind == JsonValueKind.Object ? ReadStr(x, "name") : null;
                            if (!string.IsNullOrWhiteSpace(name)) authors.Add(name!);
                        }
                    }

                    return new JarInfo("Fabric", ReadStr(r, "id"), ReadStr(r, "name"), ReadStr(r, "version"),
                                       string.Join(", ", authors), ReadStr(r, "description"));
                }

                foreach (string toml in new[] { "META-INF/neoforge.mods.toml", "META-INF/mods.toml" })
                {
                    var entry = zip.GetEntry(toml);
                    if (entry == null) continue;

                    using var reader = new StreamReader(entry.Open());
                    string t = reader.ReadToEnd();
                    return new JarInfo(toml.Contains("neoforge") ? "NeoForge" : "Forge",
                                       TomlValue(t, "modId"), TomlValue(t, "displayName"), TomlValue(t, "version"),
                                       TomlValue(t, "authors"), TomlValue(t, "description"));
                }
            }
            catch
            {
            }
            return null;
        }

        private static string TomlValue(string toml, string key)
        {
            var m = Regex.Match(toml,
                @"^[ \t]*" + key + @"[ \t]*=[ \t]*(?:""""""(?<v>.*?)""""""|'''(?<v>.*?)'''|""(?<v>[^""\r\n]*)""|'(?<v>[^'\r\n]*)')",
                RegexOptions.Multiline | RegexOptions.Singleline);

            string v = m.Success ? m.Groups["v"].Value.Trim() : "";
            return v.StartsWith("${") ? "" : v;
        }

        private static async Task<string> Sha1OfFileAsync(string file)
        {
            await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
            return Convert.ToHexString(await SHA1.HashDataAsync(fs)).ToLowerInvariant();
        }

        private async Task FillTitlesAsync(IEnumerable<string> ids)
        {
            var need = ids.Where(i => !modTitleCache.ContainsKey(i)).Distinct().ToList();

            for (int i = 0; i < need.Count; i += 100)
            {
                try
                {
                    var chunk = need.Skip(i).Take(100).ToArray();
                    string json = await http.GetStringAsync(
                        $"{ModrinthApi}/projects?ids={Uri.EscapeDataString(JsonSerializer.Serialize(chunk))}");

                    using var doc = JsonDocument.Parse(json);
                    foreach (var p in doc.RootElement.EnumerateArray())
                    {
                        string? id = p.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        string? title = p.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
                        if (id != null && title != null) modTitleCache[id] = title;
                    }
                }
                catch (Exception ex)
                {
                    Log($"[Mods] Названия проектов: {ex.Message}");
                }
            }
        }

        private async Task SyncInstalledFromDiskAsync()
        {
            if (syncingInstalled) return;
            syncingInstalled = true;

            var stamps = new List<string>();

            try
            {
                EnsureUserAgent();

                var known = new HashSet<string>(
                    installedMods.Where(ModAlive).Select(m => m.Type + "|" + m.FileName),
                    StringComparer.OrdinalIgnoreCase);

                var byHash = new Dictionary<string, (string Type, string File)>(StringComparer.OrdinalIgnoreCase);

                foreach (string type in new[] { "mod", "resourcepack", "shader" })
                {
                    string dir = ModsDirPath(type);
                    if (!Directory.Exists(dir)) continue;

                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
                        if (ext != ".jar" && ext != ".zip") continue;

                        string name = System.IO.Path.GetFileName(file);
                        if (known.Contains(type + "|" + name)) continue;

                        var fi = new FileInfo(file);
                        string stamp = $"{file}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
                        if (!modScannedFiles.Add(stamp)) continue;
                        stamps.Add(stamp);

                        try { byHash[await Sha1OfFileAsync(file)] = (type, name); }
                        catch (IOException) { }
                    }
                }

                if (byHash.Count == 0) return;

                string body = "{\"hashes\":" + JsonSerializer.Serialize(byHash.Keys.ToArray())
                              + ",\"algorithm\":\"sha1\"}";
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var resp = await http.PostAsync($"{ModrinthApi}/version_files", content);
                resp.EnsureSuccessStatusCode();

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());

                var found = new List<(ModVer Ver, string Type, string File)>();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!byHash.TryGetValue(prop.Name, out var info)) continue;
                    var ver = ParseModVersion(prop.Value);
                    if (ver != null) found.Add((ver, info.Type, info.File));
                }

                if (found.Count == 0) return;

                await FillTitlesAsync(found.Select(f => f.Ver.ProjectId));

                foreach (var f in found)
                {
                    string title = modTitleCache.TryGetValue(f.Ver.ProjectId, out var t) ? t : f.File;
                    RegisterInstalled(f.Ver, f.File, title, f.Type);
                }

                SaveInstalledMods();
                Log($"[Mods] Найдено уже установленных вне лаунчера: {found.Count}");
            }
            catch (Exception ex)
            {
                foreach (string s in stamps) modScannedFiles.Remove(s);
                Log($"[Mods] Проверка файлов на диске: {ex.Message}");
            }
            finally
            {
                syncingInstalled = false;
            }
        }
    }
}