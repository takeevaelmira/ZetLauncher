using CmlLib.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private enum DlKind { Version, Mod, ResourcePack, Shader }
        private enum DlState { Running, Stopping, Paused, Done, Failed }

        private sealed record ModFile(ModVer Ver, string Title, string Type, string Dir);

        private sealed class DownloadItem
        {
            public DlKind Kind;
            public string Key = "";
            public string Title = "";
            public string Detail = "";
            public string? IconUrl;
            public DlState State = DlState.Running;
            public double Ratio;
            public string StageKey = "stage.vanilla";
            public string? Text;
            public string? Error;
            public bool CanPause = true;
            public bool PauseRequested;
            public bool Canceling;

            public CancellationTokenSource? Cts;
            public Task RunTask = Task.CompletedTask;
            public Func<DownloadItem, CancellationToken, Task> Work = (_, _) => Task.CompletedTask;
            public Func<DownloadItem, Task>? Cleanup;
            public Action<DownloadItem>? OnDone;

            public string McVersion = "";
            public string Loader = "Vanilla";
            public string BaseDir = "";
            public MinecraftLauncher? Launcher;
            public DateTime Started = DateTime.UtcNow;
            public HashSet<string> VersionDirsBefore = new();

            public List<ModFile> ModFiles = new();
            public HashSet<string> ProjectIds = new();
            public List<string> CreatedFiles = new();
        }

        private sealed class DlRow
        {
            public Border Root = null!;
            public TextBlock Title = null!;
            public TextBlock Status = null!;
            public ProgressBar Bar = null!;
            public Button Action = null!;
            public FontIcon ActionIcon = null!;
            public Button Cancel = null!;
            public FontIcon CancelIcon = null!;
        }

        private readonly List<DownloadItem> downloads = new();
        private readonly Dictionary<DownloadItem, DlRow> dlRows = new();
        private Flyout? downloadsFlyout;
        private StackPanel? dlListPanel;
        private HyperlinkButton? dlClearButton;
        private bool downloadsFlyoutOpen;

        private static readonly Dictionary<string, (string Ru, string En)> DlStrings = new()
        {
            ["title"] = ("Загрузки", "Downloads"),
            ["empty"] = ("Сейчас ничего не скачивается", "Nothing is downloading"),
            ["clearDone"] = ("Очистить завершённые", "Clear finished"),
            ["running"] = ("Скачивается", "Downloading"),
            ["stopping"] = ("Останавливаем...", "Stopping..."),
            ["paused"] = ("На паузе", "Paused"),
            ["done"] = ("Готово", "Done"),
            ["failed"] = ("Ошибка: {0}", "Error: {0}"),
            ["noNet"] = ("Нет интернета", "No internet"),
            ["pause"] = ("Поставить на паузу", "Pause"),
            ["resume"] = ("Продолжить", "Resume"),
            ["retry"] = ("Повторить", "Retry"),
            ["cancel"] = ("Отменить и удалить скачанное", "Cancel and delete downloaded files"),
            ["remove"] = ("Убрать из списка", "Remove from list"),
            ["dirChanged"] = ("Папка игры изменена, начните загрузку заново", "Game folder changed, start the download again"),
            ["queued"] = ("Добавлено в загрузки: {0}", "Added to downloads: {0}"),
            ["alreadyDl"] = ("Это уже скачивается. Смотрите окно «Загрузки».", "This is already downloading. See the Downloads menu."),
            ["withDeps"] = ("+ зависимостей: {0}", "+ {0} dependencies"),
        };

        private static string TrD(string key) =>
            DlStrings.TryGetValue(key, out var s) ? (langSetting == "en" ? s.En : s.Ru) : key;

        private static bool IsActive(DownloadItem d) =>
            d.State is DlState.Running or DlState.Stopping or DlState.Paused;

        private bool IsProjectDownloading(string projectId) =>
            downloads.Any(d => IsActive(d) && d.ProjectIds.Contains(projectId));

        private DownloadItem? FindVersionDownload(string mcVersion)
        {
            if (path == null) return null;
            string loader = SelectedLoader;
            return downloads.FirstOrDefault(d => d.Kind == DlKind.Version && IsActive(d)
                && d.McVersion == mcVersion && d.Loader == loader
                && SamePath(d.BaseDir, path.BasePath));
        }

        private void InitDownloads() => UpdateDownloadsBadge();

        private void UpdateDownloadsBadge()
        {
            int n = downloads.Count(IsActive);
            DownloadsBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            DownloadsBadgeText.Text = n.ToString();
            ToolTipService.SetToolTip(DownloadsButton, TrD("title"));
            AutomationProperties.SetName(DownloadsButton, TrD("title"));
        }

        private void DownloadsButton_Click(object sender, RoutedEventArgs e) => ShowDownloadsFlyout();

        private void StartItem(DownloadItem item)
        {
            item.Cts = new CancellationTokenSource();
            item.PauseRequested = false;
            item.Error = null;
            item.State = DlState.Running;
            item.RunTask = RunItemCoreAsync(item, item.Cts.Token);
            NotifyDownloads(item, structural: true);
        }

        private async Task RunItemCoreAsync(DownloadItem item, CancellationToken ct)
        {
            try
            {
                await item.Work(item, ct);

                item.Ratio = 1;
                item.State = DlState.Done;
                item.Text = null;
                Log($"[Downloads] Готово: {item.Title}");
                item.OnDone?.Invoke(item);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                if (item.PauseRequested) item.State = DlState.Paused;
            }
            catch (Exception ex)
            {
                Log($"[Downloads] Ошибка ({item.Title}): {ex}");
                item.State = DlState.Failed;
                item.Text = null;

                if (IsNetworkError(ex))
                {
                    item.Error = TrD("noNet");
                    isOnline = false;
                }
                else
                {
                    item.Error = ex.Message;
                }
            }

            NotifyDownloads(item, structural: true);
        }

        private void PauseDownload(DownloadItem item)
        {
            if (item.State != DlState.Running || !item.CanPause) return;

            item.PauseRequested = true;
            item.State = DlState.Stopping;
            item.Cts?.Cancel();
            NotifyDownloads(item, structural: true);
        }

        private void ResumeDownload(DownloadItem item)
        {
            if (item.State is not (DlState.Paused or DlState.Failed)) return;

            if (item.Kind == DlKind.Version && !SamePath(item.BaseDir, path.BasePath))
            {
                item.State = DlState.Failed;
                item.Error = TrD("dirChanged");
                NotifyDownloads(item, structural: true);
                return;
            }

            StartItem(item);
        }

        private async Task CancelDownloadAsync(DownloadItem item)
        {
            if (item.Canceling) return;

            if (item.State == DlState.Done)
            {
                downloads.Remove(item);
                NotifyDownloads(null, structural: true);
                return;
            }

            item.Canceling = true;

            try
            {
                if (item.State is DlState.Running or DlState.Stopping)
                {
                    item.PauseRequested = false;
                    item.State = DlState.Stopping;
                    NotifyDownloads(item, structural: true);

                    item.Cts?.Cancel();
                    try { await item.RunTask; } catch { }
                }

                item.State = DlState.Stopping;
                NotifyDownloads(item, structural: true);

                if (item.Cleanup != null)
                {
                    try { await item.Cleanup(item); }
                    catch (Exception ex) { Log($"[Downloads] Не удалось удалить файлы ({item.Title}): {ex.Message}"); }
                }
            }
            finally
            {
                downloads.Remove(item);
                Log($"[Downloads] Отменено: {item.Title}");
                NotifyDownloads(null, structural: true);
            }
        }

        private void ClearFinishedDownloads()
        {
            downloads.RemoveAll(d => d.State == DlState.Done);
            NotifyDownloads(null, structural: true);
        }

        private void SetItemRatio(DownloadItem item, double r)
        {
            r = Math.Clamp(r, 0, 1);
            if (Math.Abs(r - item.Ratio) < 0.002 && r < 1) return;

            item.Ratio = r;
            NotifyDownloads(item, structural: false);
        }

        private void NotifyDownloads(DownloadItem? item, bool structural)
        {
            UpdateDownloadsBadge();

            if (downloadsFlyoutOpen)
            {
                if (structural || item == null || !dlRows.TryGetValue(item, out var row)) RebuildDownloadRows();
                else UpdateDownloadRow(item, row);
            }

            if (structural)
            {
                UpdatePlayButton();
                if (modsOverlay != null) RefreshInstalledButtons();
            }
            else if (item != null && item.Kind == DlKind.Version)
            {
                MirrorDownloadToPlay(item);
            }
        }

        private void MirrorDownloadToPlay(DownloadItem item)
        {
            if (isBusy || path == null || VersionComboBox.SelectedItem is not string name) return;
            if (FindVersionDownload(name) != item) return;
            ApplyDownloadToPlayButton(item);
        }

        private void ApplyDownloadToPlayButton(DownloadItem item)
        {
            PlayButtonBackground.Fill = GrayBrush;
            PlayButtonProgress.Width = PlayButton.ActualWidth * Math.Clamp(item.Ratio, 0, 1);

            string pct = $"{item.Ratio * 100:0}%";
            PlayButtonText.Text = item.State switch
            {
                DlState.Paused => $"{TrD("paused")} {pct}",
                DlState.Stopping => TrD("stopping"),
                _ => item.Text ?? $"{Tr(item.StageKey)} {pct}"
            };
        }

        private void StartVersionDownload(string mcVersion)
        {
            string loader = SelectedLoader;
            string baseDir = path.BasePath;
            string key = $"{baseDir}|{loader}|{mcVersion}";

            if (downloads.Any(d => d.Key == key && IsActive(d))) return;
            downloads.RemoveAll(d => d.Key == key);

            var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string vdir = System.IO.Path.Combine(baseDir, "versions");
                if (Directory.Exists(vdir))
                    foreach (string d in Directory.GetDirectories(vdir))
                        before.Add(System.IO.Path.GetFileName(d));
            }
            catch { }

            var item = new DownloadItem
            {
                Kind = DlKind.Version,
                Key = key,
                Title = loader == "Vanilla" ? $"Minecraft {mcVersion}" : $"Minecraft {mcVersion} · {loader}",
                McVersion = mcVersion,
                Loader = loader,
                BaseDir = baseDir,
                Launcher = launcher,
                VersionDirsBefore = before,
                Started = DateTime.UtcNow
            };
            item.Work = VersionWorkAsync;
            item.Cleanup = CleanupVersionItemAsync;
            item.OnDone = OnVersionDone;

            downloads.Add(item);
            Log($"[Downloads] Старт: {item.Title}");
            StartItem(item);
        }

        private async Task VersionWorkAsync(DownloadItem item, CancellationToken ct)
        {
            if (!isOnline) throw new HttpRequestException("offline");

            var ctx = new InstallCtx
            {
                Launcher = item.Launcher!,
                BaseDir = item.BaseDir,
                Ct = ct,
                Ranged = true,
                Sink = r => SetItemRatio(item, r),
                OnStage = key =>
                {
                    item.StageKey = key;
                    item.Text = null;
                    NotifyDownloads(item, structural: false);
                },
                OnText = text =>
                {
                    item.Text = text;
                    NotifyDownloads(item, structural: false);
                }
            };

            await EnsureInstalledAsync(item.McVersion, item.Loader, ctx);
        }

        private void OnVersionDone(DownloadItem item)
        {
            if (path != null && SamePath(item.BaseDir, path.BasePath))
                NoteVersionInstalled(item.McVersion);
        }

        private async Task CleanupVersionItemAsync(DownloadItem item)
        {
            var others = downloads
                .Where(d => d != item && d.Kind == DlKind.Version && IsActive(d)
                            && SamePath(d.BaseDir, item.BaseDir))
                .ToList();

            bool otherSameMc = others.Any(d => d.McVersion == item.McVersion);
            bool otherSameLoader = others.Any(d => d.McVersion == item.McVersion && d.Loader == item.Loader);
            bool noOthers = others.Count == 0;

            string baseDir = item.BaseDir;
            string mc = item.McVersion;
            string loader = item.Loader;
            DateTime since = item.Started.AddSeconds(-1);
            var before = item.VersionDirsBefore;

            await Task.Run(() =>
            {
                string vdir = System.IO.Path.Combine(baseDir, "versions");
                if (Directory.Exists(vdir))
                {
                    foreach (string d in Directory.GetDirectories(vdir))
                    {
                        string id = System.IO.Path.GetFileName(d);
                        if (before.Contains(id)) continue;

                        bool vanilla = id == mc && !otherSameMc;
                        bool loaderDir = loader != "Vanilla" && id != mc
                                         && DetectLoader(id) == loader && !otherSameLoader;

                        if (vanilla || loaderDir)
                        {
                            try { Directory.Delete(d, true); Log($"[Downloads] Удалена папка версии: {id}"); }
                            catch (Exception ex) { Log($"[Downloads] Не удалось удалить {id}: {ex.Message}"); }
                        }
                    }
                }

                if (noOthers)
                {
                    foreach (string sub in new[] { "libraries", "assets", "runtime" })
                    {
                        string dir = System.IO.Path.Combine(baseDir, sub);
                        if (!Directory.Exists(dir)) continue;
                        DeleteFilesNewerThan(dir, since);
                        PruneEmptyDirs(dir, isRoot: true);
                    }
                }
            });
        }

        private static void DeleteFilesNewerThan(string dir, DateTime sinceUtc)
        {
            try
            {
                foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        if (File.GetCreationTimeUtc(f) >= sinceUtc) File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void PruneEmptyDirs(string dir, bool isRoot)
        {
            try
            {
                foreach (string d in Directory.GetDirectories(dir)) PruneEmptyDirs(d, isRoot: false);
                if (!isRoot && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch { }
        }

        private void StartModDownload(ModHit hit, List<ModFile> files, string detail)
        {
            var kind = hit.Type switch
            {
                "resourcepack" => DlKind.ResourcePack,
                "shader" => DlKind.Shader,
                _ => DlKind.Mod
            };

            if (files.Count > 1)
                detail += (detail == "" ? "" : " · ") + string.Format(TrD("withDeps"), files.Count - 1);

            var item = new DownloadItem
            {
                Kind = kind,
                Title = hit.Title,
                Detail = detail,
                IconUrl = hit.Icon,
                BaseDir = ModsRoot,
                ModFiles = files,
                ProjectIds = files.Select(f => f.Ver.ProjectId).ToHashSet()
            };
            item.Work = ModWorkAsync;
            item.Cleanup = CleanupModItemAsync;

            downloads.Add(item);
            Log($"[Downloads] Старт: {item.Title}");
            StartItem(item);
        }

        private async Task ModWorkAsync(DownloadItem item, CancellationToken ct)
        {
            EnsureUserAgent();
            var files = item.ModFiles;

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();

                var f = files[i];
                string target = System.IO.Path.Combine(f.Dir, f.Ver.FileName);
                item.Text = f.Ver.FileName;
                NotifyDownloads(item, structural: false);

                if (FileOk(target))
                {
                    Log($"[Mods] Уже есть: {f.Ver.FileName}");
                    RegisterInstalledIn(item.BaseDir, f.Ver, f.Ver.FileName, f.Title, f.Type);
                    SetItemRatio(item, (i + 1.0) / files.Count);
                    continue;
                }

                int index = i;
                await DownloadResumableAsync(f.Ver.Url, target,
                    new Progress<double>(r => SetItemRatio(item, (index + r) / files.Count)), ct);

                if (!item.CreatedFiles.Contains(target)) item.CreatedFiles.Add(target);

                if (f.Ver.Sha1 != null && !await Sha1MatchesAsync(target, f.Ver.Sha1))
                {
                    File.Delete(target);
                    item.CreatedFiles.Remove(target);
                    throw new InvalidDataException(TrM("hash"));
                }

                RegisterInstalledIn(item.BaseDir, f.Ver, f.Ver.FileName, f.Title, f.Type);
                Log($"[Mods] Скачано: {f.Ver.FileName}");
                SetItemRatio(item, (i + 1.0) / files.Count);
            }
        }

        private async Task CleanupModItemAsync(DownloadItem item)
        {
            var created = new HashSet<string>(item.CreatedFiles, StringComparer.OrdinalIgnoreCase);
            var targets = item.ModFiles.Select(f => System.IO.Path.Combine(f.Dir, f.Ver.FileName)).ToList();

            await Task.Run(() =>
            {
                foreach (string t in targets)
                {
                    try
                    {
                        if (File.Exists(t + ".part")) File.Delete(t + ".part");
                        if (created.Contains(t) && File.Exists(t)) File.Delete(t);
                    }
                    catch (Exception ex)
                    {
                        Log($"[Downloads] Не удалось удалить {t}: {ex.Message}");
                    }
                }
            });

            foreach (var f in item.ModFiles)
            {
                string t = System.IO.Path.Combine(f.Dir, f.Ver.FileName);
                if (!created.Contains(t)) continue;
                UpdateRegistry(item.BaseDir, list => list.RemoveAll(m => m.Type == f.Type
                    && string.Equals(m.FileName, f.Ver.FileName, StringComparison.OrdinalIgnoreCase)));
            }
        }

        private static async Task DownloadResumableAsync(
            string url, string target, IProgress<double>? progress, CancellationToken ct, bool retried = false)
        {
            string part = target + ".part";
            long existing = File.Exists(part) ? new FileInfo(part).Length : 0;

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && !retried)
            {
                File.Delete(part);
                await DownloadResumableAsync(url, target, progress, ct, retried: true);
                return;
            }
            resp.EnsureSuccessStatusCode();

            bool append = resp.StatusCode == HttpStatusCode.PartialContent && existing > 0;
            if (!append) existing = 0;

            long? len = resp.Content.Headers.ContentLength;
            long? total = len.HasValue ? len.Value + existing : null;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(part, append ? FileMode.Append : FileMode.Create,
                             FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long read = existing;
                int n;

                while ((n = await src.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;

                    progress?.Report(total is > 0
                        ? Math.Clamp((double)read / total.Value, 0, 1)
                        : Math.Min(0.95, 1 - Math.Exp(-read / 400_000.0)));
                }
            }

            if (new FileInfo(part).Length == 0) throw new InvalidDataException("empty file");
            File.Move(part, target, overwrite: true);
        }

        private static string KindGlyph(DlKind k) => k switch
        {
            DlKind.Mod => "\xE7C3",
            DlKind.ResourcePack => "\xEB9F",
            DlKind.Shader => "\xE706",
            _ => "\xE74C"
        };

        private void ShowDownloadsFlyout(FrameworkElement? anchor = null)
        {
            anchor ??= DownloadsButton;
            bool light = IsLightTheme;

            var bg = new SolidColorBrush(light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 30, 30, 36));
            var border = new SolidColorBrush(light ? Color.FromArgb(255, 208, 208, 217) : Color.FromArgb(255, 51, 51, 61));

            var root = new Grid
            {
                Width = 400,
                RequestedTheme = DialogTheme,
                Padding = new Thickness(16, 14, 16, 16),
                RowSpacing = 10
            };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            header.Children.Add(new TextBlock
            {
                Text = TrD("title"),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });

            dlClearButton = new HyperlinkButton
            {
                Content = TrD("clearDone"),
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 12,
                Visibility = Visibility.Collapsed
            };
            dlClearButton.Click += (_, _) => ClearFinishedDownloads();
            Grid.SetColumn(dlClearButton, 1);
            header.Children.Add(dlClearButton);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            dlListPanel = new StackPanel { Spacing = 8 };
            var scroll = new ScrollViewer
            {
                Content = dlListPanel,
                MaxHeight = 440,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var style = new Style(typeof(FlyoutPresenter));
            style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(14)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.BackgroundProperty, bg));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, border));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));

            downloadsFlyout = new Flyout
            {
                Content = root,
                Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
                FlyoutPresenterStyle = style
            };
            downloadsFlyout.Closed += (_, _) => downloadsFlyoutOpen = false;

            downloadsFlyoutOpen = true;
            RebuildDownloadRows();
            downloadsFlyout.ShowAt(anchor);
        }

        private void RebuildDownloadRows()
        {
            if (dlListPanel == null) return;

            dlListPanel.Children.Clear();
            dlRows.Clear();

            if (dlClearButton != null)
                dlClearButton.Visibility = downloads.Any(d => d.State == DlState.Done)
                    ? Visibility.Visible : Visibility.Collapsed;

            if (downloads.Count == 0)
            {
                dlListPanel.Children.Add(new TextBlock
                {
                    Text = TrD("empty"),
                    Foreground = MutedBrush,
                    Margin = new Thickness(0, 8, 0, 8),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                return;
            }

            foreach (var item in Enumerable.Reverse(downloads))
            {
                var row = BuildDownloadRow(item);
                dlRows[item] = row;
                dlListPanel.Children.Add(row.Root);
                UpdateDownloadRow(item, row);
            }
        }

        private DlRow BuildDownloadRow(DownloadItem item)
        {
            bool light = IsLightTheme;
            var row = new DlRow();

            row.Root = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Background = new SolidColorBrush(light ? Color.FromArgb(255, 244, 244, 247) : Color.FromArgb(255, 42, 42, 48))
            };

            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(light ? Color.FromArgb(255, 228, 228, 233) : Color.FromArgb(255, 30, 30, 36))
            };
            if (item.IconUrl != null && Uri.TryCreate(item.IconUrl, UriKind.Absolute, out var iconUri))
            {
                icon.Child = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    Source = new BitmapImage { UriSource = iconUri, DecodePixelWidth = 80 }
                };
            }
            else
            {
                icon.Child = new FontIcon
                {
                    Glyph = KindGlyph(item.Kind),
                    FontSize = 18,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            Grid.SetColumn(icon, 0);
            Grid.SetColumn(icon, 0);

            var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            row.Title = new TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            row.Status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush };
            row.Bar = new ProgressBar { Minimum = 0, Maximum = 100, Foreground = GreenBrush };
            info.Children.Add(row.Title);
            info.Children.Add(row.Status);
            info.Children.Add(row.Bar);
            Grid.SetColumn(info, 1);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center
            };

            row.ActionIcon = new FontIcon { Glyph = "\uE769", FontSize = 13 };
            row.Action = MakeRowButton(row.ActionIcon);
            row.Action.Click += (_, _) =>
            {
                if (item.State is DlState.Paused or DlState.Failed) ResumeDownload(item);
                else PauseDownload(item);
            };

            row.CancelIcon = new FontIcon { Glyph = "\uE711", FontSize = 13 };
            row.Cancel = MakeRowButton(row.CancelIcon);
            row.Cancel.Click += async (_, _) => await CancelDownloadAsync(item);

            buttons.Children.Add(row.Action);
            buttons.Children.Add(row.Cancel);
            Grid.SetColumn(buttons, 2);

            g.Children.Add(icon);
            g.Children.Add(info);
            g.Children.Add(buttons);
            row.Root.Child = g;
            return row;
        }

        private static Button MakeRowButton(FontIcon icon) => new()
        {
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = icon
        };

        private void UpdateDownloadRow(DownloadItem item, DlRow row)
        {
            row.Title.Text = item.Title;

            string pct = $"{item.Ratio * 100:0}%";
            string prefix = item.Detail != "" ? item.Detail + " · " : "";

            row.Status.Foreground = MutedBrush;
            row.Bar.Value = item.Ratio * 100;
            row.Bar.ShowError = item.State == DlState.Failed;
            row.Bar.ShowPaused = item.State == DlState.Paused;
            row.Bar.Visibility = item.State == DlState.Done ? Visibility.Collapsed : Visibility.Visible;

            switch (item.State)
            {
                case DlState.Running:
                    string label = item.Text ?? (item.Kind == DlKind.Version ? Tr(item.StageKey) : TrD("running"));
                    row.Status.Text = $"{prefix}{label} · {pct}";
                    break;
                case DlState.Stopping:
                    row.Status.Text = TrD("stopping");
                    break;
                case DlState.Paused:
                    row.Status.Text = $"{prefix}{TrD("paused")} · {pct}";
                    break;
                case DlState.Done:
                    row.Status.Text = $"✓ {TrD("done")}" + (item.Detail != "" ? " · " + item.Detail : "");
                    row.Status.Foreground = GreenBrush;
                    break;
                case DlState.Failed:
                    row.Status.Text = string.Format(TrD("failed"), item.Error);
                    row.Status.Foreground = RedBrush;
                    break;
            }

            bool showAction = item.State is DlState.Running or DlState.Paused or DlState.Failed or DlState.Stopping;
            row.Action.Visibility = showAction ? Visibility.Visible : Visibility.Collapsed;
            row.Action.IsEnabled = item.State != DlState.Stopping && !(item.State == DlState.Running && !item.CanPause);

            (string glyph, string tip) = item.State switch
            {
                DlState.Paused => ("\uE768", TrD("resume")),
                DlState.Failed => ("\uE72C", TrD("retry")),
                _ => ("\uE769", TrD("pause"))
            };
            row.ActionIcon.Glyph = glyph;
            ToolTipService.SetToolTip(row.Action, tip);

            row.Cancel.IsEnabled = item.State != DlState.Stopping;
            ToolTipService.SetToolTip(row.Cancel, item.State == DlState.Done ? TrD("remove") : TrD("cancel"));
        }
    }
}