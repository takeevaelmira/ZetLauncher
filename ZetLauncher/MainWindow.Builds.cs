using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private sealed class Build
        {
            public string Id = "";
            public string Name = "";
            public string Dir = "";
            public string McVersion = "";
        }

        private sealed record ModsTarget(string Name, string Root, string McVersion, bool IsMain);

        private readonly List<Build> builds = new();
        private string? activeBuildId;
        private string mainDir = "";
        private bool refreshingBuildBox;
        private bool refreshingModsBuildBox;
        private ComboBox? modsBuildBox;

        private static string BuildsFile => System.IO.Path.Combine(ConfigDir, "builds.json");

        private static readonly Dictionary<string, (string Ru, string En)> BuildStrings = new()
        {
            ["createBuild"] = ("Создать сборку", "Create build"),
            ["mainBuild"] = ("Основная", "Main"),
            ["buildTitle"] = ("Новая сборка", "New build"),
            ["buildVersion"] = ("Версия Minecraft", "Minecraft version"),
            ["buildName"] = ("Название", "Name"),
            ["buildFolder"] = ("Папка сборки", "Build folder"),
            ["buildFolderPlaceholder"] = ("Папка не выбрана", "No folder selected"),
            ["buildBrowse"] = ("Выбрать...", "Browse..."),
            ["buildCreate"] = ("Создать", "Create"),
            ["errName"] = ("Введите название сборки", "Enter a build name"),
            ["errNameUsed"] = ("Сборка с таким названием уже есть", "A build with this name already exists"),
            ["errFolder"] = ("Выберите папку для сборки (не корень диска)", "Choose a folder for the build (not a drive root)"),
            ["errFolderUsed"] = ("Эта папка уже используется основной папкой или другой сборкой", "This folder is already used by the main folder or another build"),
            ["errCreate"] = ("Не удалось создать папку: {0}", "Couldn't create the folder: {0}"),
            ["switchBusy"] = ("Сейчас идёт установка или загрузка списка версий. Подождите и повторите.", "An installation or version list update is in progress. Wait and try again."),
            ["switchFail"] = ("Не удалось открыть папку сборки: {0}", "Couldn't open the build folder: {0}"),
            ["pickTitle"] = ("Куда установить «{0}»?", "Where to install \"{0}\"?"),
            ["pickInstalled"] = ("уже установлен", "already installed"),
            ["modsBuildLabel"] = ("Сборка", "Build"),
            ["mgrBuildVersion"] = ("Minecraft {0}", "Minecraft {0}"),
            ["mgrNoVersion"] = ("версия не выбрана", "no version selected"),
            ["mgrActive"] = ("сейчас выбрана", "currently selected"),
            ["mgrDownload"] = ("Скачать моды", "Download mods"),
            ["mgrMove"] = ("Перенести", "Transfer"),
            ["mgrMoveTo"] = ("Переместить в «{0}»", "Move to \"{0}\""),
            ["mgrCopyTo"] = ("Копировать в «{0}»", "Copy to \"{0}\""),
            ["mgrMoved"] = ("Перемещено в «{1}»: {0}", "Moved to \"{1}\": {0}"),
            ["mgrCopied"] = ("Скопировано в «{1}»: {0}", "Copied to \"{1}\": {0}"),
            ["mgrVersionWarn"] = ("Внимание: мод рассчитан на {0}, а сборка «{1}» на {2}.", "Warning: the mod targets {0}, but build \"{1}\" uses {2}."),
            ["mgrBuild"] = ("Сборка", "Build"),
            ["deleteBuild"] = ("Удалить сборку", "Delete build"),
            ["deleteBuildTitle"] = ("Удалить сборку «{0}»?", "Delete build \"{0}\"?"),
            ["deleteBuildNote"] = ("Сборка исчезнет из лаунчера. Файлы в её папке останутся на диске, если не отметить удаление ниже.", "The build will disappear from the launcher. Files in its folder stay on disk unless you tick deletion below."),
            ["deleteBuildFiles"] = ("Удалить также папку со всеми файлами: миры, моды, настройки", "Also delete the folder with all its files: worlds, mods, settings"),
            ["deleteBuildBusy"] = ("Сборка сейчас используется: дождитесь окончания загрузок и повторите.", "The build is in use: wait for downloads to finish and try again."),
            ["deleteBuildFail"] = ("Не удалось удалить папку: {0}", "Couldn't delete the folder: {0}"),
        };

        private static string TrB(string key) =>
            BuildStrings.TryGetValue(key, out var s) ? (langSetting == "en" ? s.En : s.Ru) : key;

        private void LoadBuilds()
        {
            builds.Clear();
            activeBuildId = null;

            try
            {
                if (!File.Exists(BuildsFile)) return;

                using var doc = JsonDocument.Parse(File.ReadAllText(BuildsFile));
                var r = doc.RootElement;

                string active = ReadStr(r, "active");
                activeBuildId = active == "" ? null : active;

                if (r.TryGetProperty("builds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in arr.EnumerateArray())
                    {
                        var b = new Build
                        {
                            Id = ReadStr(e, "id"),
                            Name = ReadStr(e, "name"),
                            Dir = ReadStr(e, "dir"),
                            McVersion = ReadStr(e, "mcVersion")
                        };
                        if (b.Id != "" && b.Name != "" && b.Dir != "") builds.Add(b);
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"[Builds] Не удалось прочитать builds.json: {ex.Message}");
            }
        }

        private void SaveBuilds()
        {
            try
            {
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    w.WriteStartObject();
                    if (activeBuildId != null) w.WriteString("active", activeBuildId);
                    w.WriteStartArray("builds");
                    foreach (var b in builds)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", b.Id);
                        w.WriteString("name", b.Name);
                        w.WriteString("dir", b.Dir);
                        w.WriteString("mcVersion", b.McVersion);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }

                Directory.CreateDirectory(ConfigDir);
                File.WriteAllBytes(BuildsFile, ms.ToArray());
            }
            catch (Exception ex)
            {
                Log($"[Builds] Не удалось сохранить builds.json: {ex.Message}");
            }
        }

        private List<ModsTarget> AllTargets()
        {
            var list = new List<ModsTarget> { new(TrB("mainBuild"), mainDir, "", true) };
            list.AddRange(builds.Select(b => new ModsTarget(b.Name, NormalizeDir(b.Dir), b.McVersion, false)));
            return list;
        }

        private void InitBuilds()
        {
            BuildComboBox.SelectionChanged += async (_, _) =>
            {
                if (refreshingBuildBox || BuildComboBox.SelectedIndex < 0) return;

                int i = BuildComboBox.SelectedIndex;
                var target = i == 0 ? null : builds[i - 1];
                if (target?.Id == activeBuildId) return;

                await SwitchBuildAsync(target);
            };

            ApplyBuildsLanguage();
        }

        private void ApplyBuildsLanguage()
        {
            CreateBuildText.Text = TrB("createBuild");
            UpdateBuildUi();
        }

        private void UpdateBuildUi()
        {
            BuildComboBox.Visibility = builds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            refreshingBuildBox = true;
            try
            {
                BuildComboBox.Items.Clear();
                BuildComboBox.Items.Add(TrB("mainBuild"));
                foreach (var b in builds) BuildComboBox.Items.Add(b.Name);

                int index = builds.FindIndex(b => b.Id == activeBuildId);
                BuildComboBox.SelectedIndex = index + 1;
            }
            finally
            {
                refreshingBuildBox = false;
            }
        }

        private async Task ShowBuildMessageAsync(string title, string text)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = title,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Width = 380 },
                CloseButtonText = Tr("close")
            };
            await dialog.ShowAsync();
        }

        private async Task SwitchBuildAsync(Build? build)
        {
            try
            {
                if (isBusy || reloadingVersions)
                {
                    await ShowBuildMessageAsync(TrB("createBuild"), TrB("switchBusy"));
                    return;
                }

                string dir = build != null ? NormalizeDir(build.Dir) : mainDir;

                if (SamePath(dir, path.BasePath))
                {
                    activeBuildId = build?.Id;
                    SaveBuilds();
                    return;
                }

                if (!TryPrepareDir(dir, out var error))
                {
                    await ShowBuildMessageAsync(TrB("createBuild"), string.Format(TrB("switchFail"), error));
                    return;
                }

                Log($"[Builds] Папка игры: {path.BasePath} -> {dir}");

                activeBuildId = build?.Id;
                modsRootOverride = null;
                CreateLaunchers(dir);
                SaveBuilds();
                UpdateFolderUi();

                await ReloadVersionsAsync();

                if (build != null && build.McVersion != ""
                    && VersionComboBox.ItemsSource is List<string> items && items.Contains(build.McVersion))
                {
                    VersionComboBox.SelectedItem = build.McVersion;
                }
            }
            finally
            {
                UpdateBuildUi();
            }
        }

        private async void CreateBuildButton_Click(object sender, RoutedEventArgs e) => await ShowCreateBuildDialogAsync();

        private List<string> GetBuildVersionChoices()
        {
            if (isOnline && allVersions.Count > 0)
            {
                return allVersions
                    .Where(v => string.Equals(v.Type, "release", StringComparison.OrdinalIgnoreCase))
                    .Select(v => v.Name)
                    .ToList();
            }

            ScanLocalVersions();
            return localVersions.Values
                .Where(v => v.Type == "release")
                .OrderByDescending(v => v.Released)
                .Select(v => v.Name)
                .ToList();
        }

        private string? ValidateNewBuild(string name, string folder)
        {
            if (name.Length == 0) return TrB("errName");
            if (name.Equals(TrB("mainBuild"), StringComparison.CurrentCultureIgnoreCase)
                || builds.Any(b => b.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
                return TrB("errNameUsed");

            if (folder.Length == 0 || !System.IO.Path.IsPathRooted(folder)) return TrB("errFolder");

            string dir;
            try { dir = NormalizeDir(folder); }
            catch { return TrB("errFolder"); }

            string root = System.IO.Path.GetPathRoot(dir) ?? "";
            if (string.Equals(root.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return TrB("errFolder");
            if (SamePath(dir, mainDir) || builds.Any(b => SamePath(b.Dir, dir))) return TrB("errFolderUsed");
            return null;
        }

        private async Task<string?> PickBuildFolderAsync()
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FolderPicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder
                };
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

                var folder = await picker.PickSingleFolderAsync();
                return folder?.Path;
            }
            catch (Exception ex)
            {
                Log($"[Builds] Ошибка выбора папки: {ex.Message}");
                return null;
            }
        }

        private async Task ShowCreateBuildDialogAsync()
        {
            var green = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));

            var versionBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            versionBox.Resources["ComboBoxFocusedBorderBrush"] = green;
            foreach (string v in GetBuildVersionChoices()) versionBox.Items.Add(v);
            if (VersionComboBox.SelectedItem is string cur && versionBox.Items.Contains(cur)) versionBox.SelectedItem = cur;
            else if (versionBox.Items.Count > 0) versionBox.SelectedIndex = 0;

            var nameBox = new TextBox { MaxLength = 32 };
            var folderBox = new TextBox { PlaceholderText = TrB("buildFolderPlaceholder") };
            var browse = MakeButton(TrB("buildBrowse"), accent: false);
            browse.Padding = new Thickness(14, 6, 14, 6);
            browse.Click += async (_, _) =>
            {
                string? picked = await PickBuildFolderAsync();
                if (picked != null) folderBox.Text = picked;
            };

            var folderRow = new Grid { ColumnSpacing = 8 };
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            folderRow.Children.Add(folderBox);
            Grid.SetColumn(browse, 1);
            folderRow.Children.Add(browse);

            var error = new TextBlock { Foreground = RedBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

            var panel = new StackPanel { Spacing = 6, Width = 420 };
            panel.Children.Add(new TextBlock { Text = TrB("buildVersion"), FontWeight = FontWeights.SemiBold });
            panel.Children.Add(versionBox);
            panel.Children.Add(new TextBlock { Text = TrB("buildName"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(nameBox);
            panel.Children.Add(new TextBlock { Text = TrB("buildFolder"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(folderRow);
            panel.Children.Add(error);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = TrB("buildTitle"),
                Content = panel,
                PrimaryButtonText = TrB("buildCreate"),
                CloseButtonText = Tr("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.Resources["AccentButtonBackground"] = green;
            dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 14, 165, 115));
            dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(255, 12, 143, 100));

            dialog.PrimaryButtonClick += (_, args) =>
            {
                string? problem = ValidateNewBuild(nameBox.Text.Trim(), folderBox.Text.Trim());
                if (problem == null) return;

                error.Text = problem;
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            string dir = NormalizeDir(folderBox.Text.Trim());
            if (!TryPrepareDir(dir, out var createError))
            {
                await ShowBuildMessageAsync(TrB("createBuild"), string.Format(TrB("errCreate"), createError));
                return;
            }

            var build = new Build
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Name = nameBox.Text.Trim(),
                Dir = dir,
                McVersion = versionBox.SelectedItem as string ?? ""
            };
            builds.Add(build);
            SaveBuilds();
            UpdateBuildUi();

            await SwitchBuildAsync(build);
        }

        private async Task<bool> DeleteBuildAsync(Build build)
        {
            string dir = NormalizeDir(build.Dir);

            if (downloads.Any(d => IsActive(d) && SamePath(d.BaseDir, dir)))
            {
                await ShowBuildMessageAsync(TrB("deleteBuild"), TrB("deleteBuildBusy"));
                return false;
            }

            var deleteFiles = new CheckBox { Content = TrB("deleteBuildFiles") };
            var panel = new StackPanel { Spacing = 12, Width = 420 };
            panel.Children.Add(new TextBlock { Text = TrB("deleteBuildNote"), Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock
            {
                Text = dir,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });
            panel.Children.Add(deleteFiles);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = string.Format(TrB("deleteBuildTitle"), build.Name),
                Content = panel,
                PrimaryButtonText = TrM("delete"),
                CloseButtonText = Tr("cancel"),
                DefaultButton = ContentDialogButton.Close
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;

            if (SamePath(dir, path.BasePath))
            {
                await SwitchBuildAsync(null);
                if (SamePath(dir, path.BasePath)) return false;
            }

            if (deleteFiles.IsChecked == true)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    });
                }
                catch (Exception ex)
                {
                    Log($"[Builds] Не удалось удалить папку {dir}: {ex.Message}");
                    await ShowBuildMessageAsync(TrB("deleteBuild"), string.Format(TrB("deleteBuildFail"), ex.Message));
                    return false;
                }
            }

            builds.Remove(build);
            SaveBuilds();
            UpdateBuildUi();
            return true;
        }

        private async Task OpenModsCatalogAsync(string? root, string? mcVersion)
        {
            CloseModsOverlay();

            modsRootOverride = root != null && !SamePath(root, path.BasePath) ? root : null;
            LoadInstalledMods();
            BuildModsOverlay();
            RootGrid.Children.Add(modsOverlay);

            if (!string.IsNullOrEmpty(mcVersion)) SelectModsGameVersion(mcVersion);

            await SearchModsAsync(reset: true);
            _ = SyncInstalledAndRefreshAsync();
        }

        private void SelectModsGameVersion(string mc)
        {
            foreach (var item in modsVersionBox.Items)
            {
                if (item is string s && s.Equals(mc, StringComparison.OrdinalIgnoreCase))
                {
                    modsVersionBox.SelectedItem = item;
                    return;
                }
            }

            modsVersionBox.Items.Add(mc);
            modsVersionBox.SelectedItem = mc;
        }

        private void SetModsRoot(string root)
        {
            modsRootOverride = SamePath(root, path.BasePath) ? null : root;
            LoadInstalledMods();
            if (modsOverlay != null) RefreshInstalledButtons();

            if (modsBuildBox != null)
            {
                var targets = AllTargets();
                int i = targets.FindIndex(t => SamePath(t.Root, ModsRoot));
                if (i >= 0 && modsBuildBox.SelectedIndex != i)
                {
                    refreshingModsBuildBox = true;
                    modsBuildBox.SelectedIndex = i;
                    refreshingModsBuildBox = false;
                }
            }
        }

        private UIElement BuildModsBuildSelector()
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(12, 0, 0, 0)
            };
            panel.Children.Add(new TextBlock
            {
                Text = TrB("modsBuildLabel"),
                Foreground = MutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            var targets = AllTargets();
            var box = new ComboBox { MinWidth = 170 };
            box.Resources["ComboBoxFocusedBorderBrush"] = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            foreach (var t in targets) box.Items.Add(t.Name);

            int current = targets.FindIndex(t => SamePath(t.Root, ModsRoot));
            box.SelectedIndex = current < 0 ? 0 : current;
            box.SelectionChanged += (_, _) =>
            {
                if (refreshingModsBuildBox || box.SelectedIndex < 0) return;
                SetModsRoot(targets[box.SelectedIndex].Root);
            };

            modsBuildBox = box;
            panel.Children.Add(box);
            return panel;
        }

        private async Task<string?> PickModsTargetAsync(ModHit hit)
        {
            var targets = AllTargets();
            var radios = new RadioButtons();
            int selected = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                bool has = ReadRegistry(t.Root).Any(m => m.ProjectId == hit.Id);

                string label = t.Name
                    + (t.McVersion != "" ? $" ({t.McVersion})" : "")
                    + (has ? " — " + TrB("pickInstalled") : "");
                radios.Items.Add(label);

                if (SamePath(t.Root, ModsRoot)) selected = i;
            }
            radios.SelectedIndex = selected;

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = string.Format(TrB("pickTitle"), hit.Title),
                Content = new StackPanel { Width = 400, Children = { radios } },
                PrimaryButtonText = TrM("download"),
                CloseButtonText = TrM("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.Resources["AccentButtonBackground"] = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 14, 165, 115));
            dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(255, 12, 143, 100));

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
            return radios.SelectedIndex >= 0 ? targets[radios.SelectedIndex].Root : null;
        }
    }
}