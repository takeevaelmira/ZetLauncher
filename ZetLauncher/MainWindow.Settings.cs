using CmlLib.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private string themeSetting = "dark";
        private static string langSetting = "ru";

        private bool settingsOpen;
        private bool syncingSettingsUi;
        private bool syncingRam;

        private int ramMb = 4096;
        private string? gameDirSetting;

        private readonly List<(Button Button, Border Selected, TextBlock Label, int Mb)> ramPresets = new();

        private static readonly SolidColorBrush RedBrush = new(Color.FromArgb(255, 239, 68, 68));

        private ElementTheme DialogTheme =>
            IsLightTheme ? ElementTheme.Light : ElementTheme.Dark;

        private bool IsLightTheme => RootGrid.ActualTheme == ElementTheme.Light;

        private static readonly Dictionary<string, (string Ru, string En)> Strings = new()
        {
            ["mods"] = ("Моды", "Mods"),
            ["releases"] = ("Релизы", "Releases"),
            ["snapshots"] = ("Снапшоты", "Snapshots"),
            ["betas"] = ("Беты", "Betas"),
            ["alphas"] = ("Альфы", "Alphas"),
            ["modsFolder"] = ("Папка модов", "Mods folder"),
            ["loadingVersions"] = ("Загрузка версий...", "Loading versions..."),
            ["selectVersion"] = ("Выберите версию", "Select a version"),
            ["noFilterVersions"] = ("Нет версий по фильтру", "No versions match the filter"),
            ["noDownloaded"] = ("Нет скачанных версий", "No downloaded versions"),

            ["play"] = ("ИГРАТЬ", "PLAY"),
            ["install"] = ("УСТАНОВИТЬ", "INSTALL"),
            ["noInternet"] = ("НЕТ ИНТЕРНЕТА", "NO INTERNET"),
            ["checkingNetwork"] = ("ПРОВЕРКА СЕТИ...", "CHECKING NETWORK..."),
            ["checking"] = ("ПРОВЕРКА...", "CHECKING..."),
            ["launching"] = ("ЗАПУСК...", "LAUNCHING..."),
            ["gameClosed"] = ("ИГРА ЗАКРЫЛАСЬ", "GAME CLOSED"),
            ["error"] = ("ОШИБКА", "ERROR"),
            ["installingLoader"] = ("УСТАНОВКА", "INSTALLING"),
            ["stage.vanilla"] = ("ВАНИЛЬ", "VANILLA"),
            ["stage.download"] = ("ЗАГРУЗКА", "DOWNLOADING"),
            ["stage.libs"] = ("БИБЛИОТЕКИ", "LIBRARIES"),

            ["profile"] = ("Профиль", "Profile"),
            ["extrasMissingTitle"] = ("Установите дополнительные элементы", "Install additional components"),
            ["extrasMissingDesc"] = ("Они требуются для работы профиля, и не только.", "They are required for the profile, and more."),
            ["installExtras"] = ("Установить дополнительные элементы", "Install additional components"),

            ["settings"] = ("Настройки", "Settings"),
            ["close"] = ("Закрыть", "Close"),
            ["theme"] = ("Тема", "Theme"),
            ["themeSystem"] = ("Системная", "System"),
            ["themeLight"] = ("Светлая", "Light"),
            ["themeDark"] = ("Тёмная", "Dark"),
            ["language"] = ("Язык", "Language"),

            ["memory"] = ("Память для игры", "Game memory"),
            ["memoryHint"] = ("Сколько оперативной памяти получит Minecraft. Для ванили хватит 2–4 ГБ, для сборок с модами — 6–8 ГБ.",
                              "How much RAM Minecraft gets. 2–4 GB is enough for vanilla, 6–8 GB for modpacks."),
            ["memoryTotal"] = ("Всего в системе: {0}", "System total: {0}"),
            ["memoryWarn"] = ("Слишком много: Windows и другим программам может не хватить памяти, игра будет тормозить.",
                              "Too much: Windows and other apps may run short of memory and the game may lag."),
            ["gb"] = ("ГБ", "GB"),

            ["gameFolder"] = ("Папка Minecraft", "Minecraft folder"),
            ["folderNote"] = ("Здесь хранятся версии, моды, миры и ресурсы. При смене папки старые файлы не переносятся.",
                              "Versions, mods, worlds and resources are stored here. Existing files are not moved when you change the folder."),
            ["folderChange"] = ("Выбрать", "Choose"),
            ["folderOpen"] = ("Открыть", "Open"),
            ["folderReset"] = ("По умолчанию", "Default"),
            ["folderFree"] = ("Свободно: {0}", "Free: {0}"),
            ["folderBusy"] = ("Дождитесь окончания установки или запуска.", "Wait for the installation or launch to finish."),
            ["folderChanged"] = ("Папка изменена", "Folder changed"),
            ["folderNoAccess"] = ("Нет доступа к папке: {0}", "Can't write to this folder: {0}"),

            ["welcomeTitle"] = ("Добро пожаловать в этот лаунчер", "Welcome to this launcher"),
            ["welcomeText"] = ("Для некоторых функций нужны дополнительные элементы. Их можно установить сейчас или позже.",
                               "Some features need additional components. You can install them now or later."),
            ["skip"] = ("Пропустить", "Skip"),
            ["installTitle"] = ("Установка", "Installation"),
            ["downloading"] = ("Скачиваем дополнительные элементы...", "Downloading additional components..."),
            ["installed"] = ("Элементы установлены", "Components installed"),
            ["retry"] = ("Повторить", "Retry"),
            ["cancel"] = ("Отмена", "Cancel"),
            ["done"] = ("Готово", "Done"),
            ["noInternetRetry"] = ("Нет интернета. Проверьте подключение и повторите.", "No internet. Check your connection and try again."),
            ["installFailed"] = ("Не удалось установить: {0}", "Installation failed: {0}"),
        };

        private static string Tr(string key) =>
            Strings.TryGetValue(key, out var s) ? (langSetting == "en" ? s.En : s.Ru) : key;

        private static string ConfigDir => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".zetlauncher");

        private static string NormalizeDir(string dir) =>
            System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(dir));

        private static bool SamePath(string a, string b)
        {
            try { return string.Equals(NormalizeDir(a), NormalizeDir(b), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        private static bool TryPrepareDir(string dir, out string error)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = System.IO.Path.Combine(dir, ".zet_write_test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                error = "";
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private string ResolveGameDir()
        {
            LoadBuilds();
            mainDir = ResolveMainDir();

            var active = builds.FirstOrDefault(b => b.Id == activeBuildId);
            if (active != null)
            {
                if (TryPrepareDir(active.Dir, out var buildError))
                    return NormalizeDir(active.Dir);

                Log($"[Builds] Папка сборки недоступна ({active.Dir}): {buildError}. Открываем основную папку");
            }

            activeBuildId = null;
            return mainDir;
        }

        private string ResolveMainDir()
        {
            if (!string.IsNullOrWhiteSpace(gameDirSetting))
            {
                if (TryPrepareDir(gameDirSetting, out var error))
                    return NormalizeDir(gameDirSetting);

                Log($"[Settings] Папка игры недоступна ({gameDirSetting}): {error}. Используем папку по умолчанию");
                gameDirSetting = null;
            }
            return ConfigDir;
        }

        private void CreateLaunchers(string gameDir)
        {
            path = new MinecraftPath(gameDir);
            launcher = new MinecraftLauncher(path);

            var offlineParams = MinecraftLauncherParameters.CreateDefault(path);
            offlineParams.VersionLoader = new CmlLib.Core.VersionLoader.LocalJsonVersionLoader(path);
            offlineLauncher = new MinecraftLauncher(offlineParams);
        }

        private void InitSettings()
        {
            RootGrid.ActualThemeChanged += (_, _) => _ = PushProfileThemeAsync();

            ramMb = Math.Clamp(ramMb / 512 * 512, 1024, MaxRamMb);
            SettingsPanel.Width = SettingsPanelWidth;
            SettingsPanelTransform.X = SettingsPanelWidth;

            ApplyTheme();
            ApplyLanguage();
            SyncSettingsUi();
            UpdateFolderUi();
            InitBuilds();
            InitAccount();
        }

        private void ApplyTheme()
        {
            RootGrid.RequestedTheme = themeSetting switch
            {
                "light" => ElementTheme.Light,
                "dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

            if (RootGrid != null)
            {
                string key = themeSetting switch
                {
                    "light" => "LightBgBrush",
                    "dark" => "DarkBgBrush",
                    _ => Microsoft.UI.Xaml.Application.Current.RequestedTheme == Microsoft.UI.Xaml.ApplicationTheme.Light
                         ? "LightBgBrush" : "DarkBgBrush"
                };

                if (RootGrid.Resources.TryGetValue(key, out var res) && res is Brush brush)
                {
                    RootGrid.Background = brush;
                }
            }
        }

        private async Task PushProfileThemeAsync()
        {
            var core = ProfileWebView?.CoreWebView2;
            if (core == null || !profilePageReady) return;

            try
            {
                await core.ExecuteScriptAsync($"setTheme('{(IsLightTheme ? "light" : "dark")}')");
            }
            catch (Exception ex)
            {
                Log($"[Settings] Не удалось сменить тему профиля: {ex.Message}");
            }
        }

        private void ThemeCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string tag }) return;
            if (tag == themeSetting) return;

            themeSetting = tag;
            ApplyTheme();
            SyncSettingsUi();
            SaveSettings();
        }

        private void ApplyLanguage()
        {
            ModsCatalogButtonText.Text = Tr("mods");
            ApplyBuildsLanguage();
            ApplyAccountLanguage();
            ShowReleasesCheckBox.Content = Tr("releases");
            ShowSnapshotsCheckBox.Content = Tr("snapshots");
            ShowBetaCheckBox.Content = Tr("betas");
            ShowAlphaCheckBox.Content = Tr("alphas");
            ModsFolderText.Text = Tr("modsFolder");

            ProfileTitleText.Text = Tr("profile");
            WebMissingTitleText.Text = Tr("extrasMissingTitle");
            WebMissingDescText.Text = Tr("extrasMissingDesc");
            InstallWebAssetsButton.Content = Tr("installExtras");

            SettingsTitleText.Text = Tr("settings");
            ThemeLabelText.Text = Tr("theme");
            ThemeSystemText.Text = Tr("themeSystem");
            ThemeLightText.Text = Tr("themeLight");
            ThemeDarkText.Text = Tr("themeDark");
            LanguageLabelText.Text = Tr("language");
            MemoryLabelText.Text = Tr("memory");
            MemoryHintText.Text = Tr("memoryHint");
            MemoryWarningText.Text = Tr("memoryWarn");
            FolderLabelText.Text = Tr("gameFolder");
            FolderNoteText.Text = Tr("folderNote");
            ChangeFolderText.Text = Tr("folderChange");
            OpenFolderText.Text = Tr("folderOpen");
            ResetFolderText.Text = Tr("folderReset");

            ToolTipService.SetToolTip(SettingsButton, Tr("settings"));
            AutomationProperties.SetName(SettingsButton, Tr("settings"));
            ToolTipService.SetToolTip(SettingsCloseButton, Tr("close"));
            AutomationProperties.SetName(SettingsCloseButton, Tr("close"));

            BuildRamPresets();
            UpdateMemoryUi();
            UpdateFolderUi();
            UpdateVersionPlaceholder();
            UpdatePlayButton();

            DispatcherQueue.TryEnqueue(SyncSettingsUi);
        }

        private void UpdateVersionPlaceholder()
        {
            if (VersionComboBox == null) return;

            VersionComboBox.PlaceholderText =
                !versionsLoaded ? Tr("loadingVersions")
                : VersionComboBox.Items.Count > 0 ? Tr("selectVersion")
                : isOnline ? Tr("noFilterVersions")
                : Tr("noDownloaded");
        }

        private static void SelectByTag(ComboBox box, string tag)
        {
            foreach (var item in box.Items)
            {
                if (item is ComboBoxItem cbi && cbi.Tag?.ToString() == tag)
                {
                    box.SelectedIndex = -1;
                    box.SelectedItem = cbi;
                    return;
                }
            }
        }

        private void SyncSettingsUi()
        {
            syncingSettingsUi = true;
            try
            {
                SelectByTag(LanguageComboBox, langSetting);

                ThemeSystemSel.Visibility = themeSetting == "system" ? Visibility.Visible : Visibility.Collapsed;
                ThemeLightSel.Visibility = themeSetting == "light" ? Visibility.Visible : Visibility.Collapsed;
                ThemeDarkSel.Visibility = themeSetting == "dark" ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                syncingSettingsUi = false;
            }
        }

        private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!uiReady || syncingSettingsUi) return;
            if (LanguageComboBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
            if (tag == langSetting) return;

            langSetting = tag;
            ApplyLanguage();
            SaveSettings();
        }

        private static int TotalRamMb
        {
            get
            {
                try
                {
                    long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
                    if (bytes > 0) return (int)(bytes / (1024 * 1024));
                }
                catch { }
                return 8192;
            }
        }

        private static int MaxRamMb => Math.Max(2048, Math.Min(65536, TotalRamMb * 4 / 5 / 512 * 512));

        private static string FormatGb(double mb) =>
            (mb / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " " + Tr("gb");

        private void BuildRamPresets()
        {
            RamPresetsPanel.Children.Clear();
            RamPresetsPanel.ColumnDefinitions.Clear();
            ramPresets.Clear();

            int max = MaxRamMb;
            int col = 0;

            foreach (int mb in new[] { 2048, 4096, 6144, 8192, 12288 })
            {
                if (mb > max) continue;

                var label = new TextBlock
                {
                    Text = FormatGb(mb),
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var selected = new Border
                {
                    BorderBrush = GreenBrush,
                    BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromArgb(40, 16, 185, 129)),
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                };
                var button = new Button
                {
                    Tag = mb,
                    Height = 36,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    Content = new Grid { Children = { label, selected } }
                };
                button.Click += RamPreset_Click;

                RamPresetsPanel.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(button, col++);
                RamPresetsPanel.Children.Add(button);
                ramPresets.Add((button, selected, label, mb));
            }
        }

        private void UpdateMemoryUi()
        {
            if (RamSlider == null) return;

            syncingRam = true;
            try
            {
                RamSlider.Minimum = 1024;
                RamSlider.Maximum = MaxRamMb;
                RamSlider.StepFrequency = 512;
                RamSlider.Value = ramMb;
            }
            finally
            {
                syncingRam = false;
            }

            MemoryValueText.Text = FormatGb(ramMb);
            MemoryTotalText.Text = string.Format(Tr("memoryTotal"), FormatGb(TotalRamMb));
            MemoryWarningPanel.Visibility = ramMb > TotalRamMb * 0.75 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var p in ramPresets)
                p.Selected.Visibility = p.Mb == ramMb ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RamSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!uiReady || syncingRam) return;

            int value = (int)Math.Round(e.NewValue / 512.0) * 512;
            if (value == ramMb) return;

            ramMb = value;
            UpdateMemoryUi();
            SaveSettings();
        }

        private void RamPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: int mb }) return;
            if (mb == ramMb) return;

            ramMb = mb;
            UpdateMemoryUi();
            SaveSettings();
        }

        private void UpdateFolderUi()
        {
            if (FolderPathText == null || path == null) return;

            FolderPathText.Text = path.BasePath;
            ToolTipService.SetToolTip(FolderPathText, path.BasePath);
            ResetFolderButton.IsEnabled = !SamePath(path.BasePath, ConfigDir);

            try
            {
                string? root = System.IO.Path.GetPathRoot(path.BasePath);
                if (!string.IsNullOrEmpty(root))
                {
                    long free = new DriveInfo(root).AvailableFreeSpace;
                    FolderFreeText.Text = string.Format(Tr("folderFree"), FormatGb(free / (1024.0 * 1024.0)));
                    FolderFreeText.Visibility = Visibility.Visible;
                }
                else
                {
                    FolderFreeText.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
                FolderFreeText.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowFolderStatus(string text, bool error)
        {
            FolderStatusText.Text = text;
            FolderStatusText.Foreground = error ? RedBrush : GreenBrush;
            FolderStatusText.Visibility = Visibility.Visible;
        }

        private async void ChangeFolder_Click(object sender, RoutedEventArgs e)
        {
            if (isBusy || reloadingVersions)
            {
                ShowFolderStatus(Tr("folderBusy"), true);
                return;
            }

            try
            {
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

                var folder = await picker.PickSingleFolderAsync();
                if (folder != null) await ChangeGameDirAsync(folder.Path);
            }
            catch (Exception ex)
            {
                Log($"[Settings] Ошибка выбора папки: {ex}");
                ShowFolderStatus(string.Format(Tr("folderNoAccess"), ex.Message), true);
            }
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(path.BasePath);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path.BasePath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log($"[Settings] Не удалось открыть папку: {ex.Message}");
            }
        }

        private async void ResetFolder_Click(object sender, RoutedEventArgs e) => await ChangeGameDirAsync(ConfigDir);

        private async Task ChangeGameDirAsync(string newDir)
        {
            if (isBusy || reloadingVersions)
            {
                ShowFolderStatus(Tr("folderBusy"), true);
                return;
            }

            string dir;
            try
            {
                dir = NormalizeDir(newDir);
            }
            catch (Exception ex)
            {
                ShowFolderStatus(string.Format(Tr("folderNoAccess"), ex.Message), true);
                return;
            }

            if (SamePath(dir, path.BasePath)) return;

            if (!TryPrepareDir(dir, out var error))
            {
                ShowFolderStatus(string.Format(Tr("folderNoAccess"), error), true);
                return;
            }

            Log($"[Settings] Папка игры: {path.BasePath} -> {dir}");

            gameDirSetting = SamePath(dir, ConfigDir) ? null : dir;
            mainDir = dir;
            activeBuildId = null;
            modsRootOverride = null;
            CreateLaunchers(dir);
            SaveSettings();
            SaveBuilds();

            UpdateFolderUi();
            UpdateBuildUi();
            ShowFolderStatus(Tr("folderChanged"), false);

            await ReloadVersionsAsync();
        }

        private double SettingsPanelWidth => Math.Clamp(SidePanelWidth, 380, 460);

        private void SettingsButton_Click(object sender, RoutedEventArgs e) => SetSettingsOpen(!settingsOpen);
        private void SettingsClose_Click(object sender, RoutedEventArgs e) => SetSettingsOpen(false);
        private void SettingsScrim_Tapped(object sender, TappedRoutedEventArgs e) => SetSettingsOpen(false);

        private void SetSettingsOpen(bool open)
        {
            if (open == settingsOpen) return;
            settingsOpen = open;

            double width = SettingsPanelWidth;

            if (open)
            {
                if (panelOpen) SetSidePanelOpen(false);

                SettingsPanel.Width = width;
                SettingsPanelTransform.X = width;
                SettingsPanel.Visibility = Visibility.Visible;
                SettingsScrim.Visibility = Visibility.Visible;

                FolderStatusText.Visibility = Visibility.Collapsed;
                UpdateMemoryUi();
                UpdateFolderUi();
            }

            var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
            var duration = new Duration(TimeSpan.FromMilliseconds(240));

            var slide = new DoubleAnimation
            {
                To = open ? 0 : width,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(slide, SettingsPanelTransform);
            Storyboard.SetTargetProperty(slide, "X");

            var fade = new DoubleAnimation { To = open ? 1 : 0, Duration = duration };
            Storyboard.SetTarget(fade, SettingsScrim);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var sb = new Storyboard();
            sb.Children.Add(slide);
            sb.Children.Add(fade);
            sb.Completed += (_, _) =>
            {
                if (!settingsOpen)
                {
                    SettingsPanel.Visibility = Visibility.Collapsed;
                    SettingsScrim.Visibility = Visibility.Collapsed;
                }
            };
            sb.Begin();
        }
    }
}