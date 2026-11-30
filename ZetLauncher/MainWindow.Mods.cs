using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private sealed record ModHit(string Id, string Title, string Author, string Description,
                                     string? Icon, long Downloads, string Type);

        private sealed record ModDep(string? VersionId, string? ProjectId, string Kind);

        private sealed record ModVer(string Id, string ProjectId, string Title, string VersionNumber,
                                     string Url, string FileName, string? Sha1,
                                     List<string> GameVersions, List<string> Loaders, List<ModDep> Deps);

        private const string ModrinthApi = "https://api.modrinth.com/v2";

        private Grid? modsOverlay;
        private TextBox modsSearchBox = null!;
        private ComboBox modsTypeBox = null!;
        private ComboBox modsSortBox = null!;
        private ComboBox modsVersionBox = null!;
        private readonly Dictionary<string, CheckBox> modsLoaderChecks = new();
        private StackPanel modsList = null!;
        private TextBlock modsStatus = null!;
        private ProgressBar modsProgress = null!;
        private Button modsMoreButton = null!;

        private int modsOffset;
        private int modsTotal;
        private int modsSearchToken;
        private bool modsBusy;
        private bool modsBuilt;

        private static readonly string[] ModLoaders = { "Fabric", "Forge", "NeoForge", "Quilt" };

        private static readonly Dictionary<string, (string Ru, string En)> ModStrings = new()
        {
            ["title"] = ("Моды, ресурспаки и шейдеры", "Mods, resource packs & shaders"),
            ["search"] = ("Поиск на Modrinth...", "Search Modrinth..."),
            ["typeMod"] = ("Моды", "Mods"),
            ["typePack"] = ("Ресурспаки", "Resource packs"),
            ["typeShader"] = ("Шейдеры", "Shaders"),
            ["sortRel"] = ("По релевантности", "Relevance"),
            ["sortTrend"] = ("Тренды (скачивания)", "Trending (downloads)"),
            ["sortFollows"] = ("Популярные (подписки)", "Popular (follows)"),
            ["sortNew"] = ("Новые", "Newest"),
            ["sortUpd"] = ("Недавно обновлённые", "Recently updated"),
            ["loaders"] = ("Загрузчики:", "Loaders:"),
            ["gameVersion"] = ("Версия игры:", "Game version:"),
            ["allVersions"] = ("Все", "All"),
            ["download"] = ("Скачать", "Download"),
            ["more"] = ("Показать ещё", "Load more"),
            ["loading"] = ("Загрузка...", "Loading..."),
            ["nothing"] = ("Ничего не найдено", "Nothing found"),
            ["found"] = ("Найдено: {0}", "Found: {0}"),
            ["noNet"] = ("Нет интернета или Modrinth недоступен", "No internet or Modrinth is unreachable"),
            ["noFile"] = ("Нет подходящих файлов под выбранные параметры", "No matching files for selected options"),
            ["selectVerTitle"] = ("Выбор версии для {0}", "Select version for {0}"),
            ["loaderLabel"] = ("Загрузчик:", "Loader:"),
            ["mcVersionLabel"] = ("Версия Minecraft:", "Minecraft version:"),
            ["depsTitle"] = ("Нужны зависимости (API / библиотеки)", "Dependencies required (APIs / libraries)"),
            ["depsText"] = ("Для «{0}» нужны эти библиотеки. Отметьте, что установить.", "\"{0}\" needs these libraries. Choose what to install."),
            ["required"] = ("обязательно", "required"),
            ["optional"] = ("необязательно", "optional"),
            ["install"] = ("Установить", "Install"),
            ["cancel"] = ("Отмена", "Cancel"),
            ["failed"] = ("Не удалось: {0}", "Failed: {0}"),
            ["hash"] = ("Контрольная сумма не совпала", "Checksum mismatch"),
            ["close"] = ("Закрыть", "Close"),
            ["back"] = ("← Назад", "← Back"),
            ["busy"] = ("Дождитесь завершения установки", "Wait for the installation to finish"),
            ["detailDesc"] = ("Описание", "Description"),
            ["detailGallery"] = ("Галерея", "Gallery"),
            ["detailDeps"] = ("Необходимые библиотеки и API", "Required libraries & APIs"),
            ["detailNoDeps"] = ("Дополнительные библиотеки не требуются", "No additional libraries required"),
            ["detailLoading"] = ("Загрузка описания, галереи и зависимостей...", "Loading description, gallery and dependencies..."),
            ["detailDownloads"] = ("Скачиваний: {0}", "Downloads: {0}"),
            ["detailAuthor"] = ("Автор: {0}", "Author: {0}"),
            ["installedBtn"] = ("Установлено", "Installed"),
            ["installedHint"] = ("Уже установлено. Нажмите, чтобы поставить для другой версии игры.", "Already installed. Click to install for another game version."),
            ["installedFor"] = ("Уже установлено: {0}. Ниже только версии, которых ещё нет.", "Already installed: {0}. Only versions you don't have yet are listed below."),
            ["allInstalled"] = ("Уже установлено для всех доступных версий", "Already installed for all available versions"),
            ["detailInstalled"] = ("установлено", "installed"),
            ["downloadingBtn"] = ("Скачивается", "Downloading"),
            ["delete"] = ("Удалить", "Delete"),
            ["deleteTitle"] = ("Удалить «{0}»?", "Delete \"{0}\"?"),
            ["deleteText"] = ("Будут удалены файлы:", "These files will be deleted:"),
            ["deleteNote"] = ("Библиотеки и API, которые скачались вместе с ним, останутся.", "Libraries and APIs that were downloaded with it will stay."),
            ["deletedOk"] = ("Удалено: {0}", "Deleted: {0}"),
            ["manage"] = ("Управление", "Manage"),
            ["mgrTitle"] = ("Управление модами", "Manage mods"),
            ["mgrSummary"] = ("Включено: {0} · Выключено: {1}", "Enabled: {0} · Disabled: {1}"),
            ["mgrNote"] = ("Выключенный мод не удаляется: он переезжает в папку mods_disabled и не загружается игрой. Включите его, и он вернётся в mods.", "A disabled mod is not deleted: it is moved to the mods_disabled folder and the game does not load it. Enable it to move it back to mods."),
            ["mgrScanning"] = ("Читаем папку модов...", "Reading the mods folder..."),
            ["mgrEmpty"] = ("В папке модов пока ничего нет", "The mods folder is empty"),
            ["mgrDetails"] = ("Подробнее", "Details"),
            ["mgrEnabled"] = ("Включён", "Enabled"),
            ["mgrDisabled"] = ("Выключен", "Disabled"),
            ["mgrEnabledOk"] = ("Включён: {0}", "Enabled: {0}"),
            ["mgrDisabledOk"] = ("Выключен: {0}", "Disabled: {0}"),
            ["mgrExists"] = ("Не перенесено: файл {0} уже есть в целевой папке", "Not moved: {0} already exists in the target folder"),
            ["mgrLocked"] = ("Если игра запущена, закройте её и повторите.", "If the game is running, close it and try again."),
            ["mgrDeleteNote"] = ("Файл будет удалён с диска без возможности восстановления.", "The file will be permanently deleted from the disk."),
            ["mgrState"] = ("Состояние", "State"),
            ["mgrFile"] = ("Файл", "File"),
            ["mgrSize"] = ("Размер", "Size"),
            ["mgrModified"] = ("Изменён", "Modified"),
            ["mgrPath"] = ("Расположение", "Location"),
            ["mgrLoader"] = ("Загрузчик (по файлу)", "Loader (from the file)"),
            ["mgrModId"] = ("ID мода", "Mod ID"),
            ["mgrVersion"] = ("Версия", "Version"),
            ["mgrAuthors"] = ("Авторы", "Authors"),
            ["mgrDescription"] = ("Описание", "Description"),
            ["mgrLoaders"] = ("Подходит для загрузчиков", "Works with loaders"),
            ["mgrGameVersions"] = ("Версии Minecraft", "Minecraft versions"),
            ["mgrOpenModrinth"] = ("Открыть на Modrinth", "Open on Modrinth"),
        };

        private static string TrM(string key) =>
            ModStrings.TryGetValue(key, out var s) ? (langSetting == "en" ? s.En : s.Ru) : key;

        private async void ModsCatalogButton_Click(object sender, RoutedEventArgs e) =>
            await OpenModsCatalogAsync(null, null);

        private void CloseModsOverlay()
        {
            CloseModsManager();
            modsRootOverride = null;
            modsBuildBox = null;
            if (modsOverlay != null) RootGrid.Children.Remove(modsOverlay);
            modsOverlay = null;
            modsBuilt = false;
            modButtons.Clear();
        }

        private static void EnsureUserAgent()
        {
            if (!http.DefaultRequestHeaders.UserAgent.Any())
                http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ZetLauncher/1.0 (minecraft launcher)");
        }

        private void BuildModsOverlay()
        {
            bool light = IsLightTheme;
            Color Bg = light ? Color.FromArgb(255, 244, 244, 247) : Color.FromArgb(255, 19, 19, 22);
            Color Panel = light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 30, 30, 36);
            SolidColorBrush text = new(light ? Color.FromArgb(255, 24, 24, 27) : Colors.White);

            modsOverlay = new Grid
            {
                Background = new SolidColorBrush(Bg),
                RequestedTheme = DialogTheme,
                Padding = new Thickness(24, 20, 24, 20)
            };
            modsOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            modsOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            modsOverlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            modsOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = TrM("title"),
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = text,
                VerticalAlignment = VerticalAlignment.Center
            });
            var close = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 14 }, Width = 44, Height = 38 };
            close.Click += (_, _) =>
            {
                if (modsBusy) { modsStatus.Text = TrM("busy"); return; }
                CloseModsOverlay();
            };
            var dlBtn = new Button { Content = new FontIcon { Glyph = "\uE896", FontSize = 14 }, Width = 44, Height = 38 };
            dlBtn.Click += (_, _) => ShowDownloadsFlyout(dlBtn);
            ToolTipService.SetToolTip(dlBtn, TrD("title"));

            var headerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var manageContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            manageContent.Children.Add(new FontIcon { Glyph = "\uE8F1", FontSize = 14 });
            manageContent.Children.Add(new TextBlock { Text = TrM("manage"), VerticalAlignment = VerticalAlignment.Center });
            var manageBtn = new Button { Content = manageContent, Height = 38, Padding = new Thickness(14, 0, 14, 0) };
            manageBtn.Click += async (_, _) => await ShowModsManagerAsync();
            headerButtons.Children.Add(manageBtn);
            headerButtons.Children.Add(dlBtn);
            headerButtons.Children.Add(close);
            Grid.SetColumn(headerButtons, 1);
            header.Children.Add(headerButtons);
            Grid.SetRow(header, 0);
            modsOverlay.Children.Add(header);

            var bar = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 12) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            modsSearchBox = new TextBox { PlaceholderText = TrM("search"), Height = 38 };
            modsSearchBox.TextChanged += async (_, _) =>
            {
                int token = ++modsSearchToken;
                await Task.Delay(450);
                if (token == modsSearchToken) await SearchModsAsync(reset: true);
            };
            Grid.SetColumn(modsSearchBox, 0);

            modsTypeBox = new ComboBox { Width = 170, Height = 38 };
            AddItem(modsTypeBox, TrM("typeMod"), "mod");
            AddItem(modsTypeBox, TrM("typePack"), "resourcepack");
            AddItem(modsTypeBox, TrM("typeShader"), "shader");
            modsTypeBox.SelectedIndex = 0;
            modsTypeBox.SelectionChanged += async (_, _) =>
            {
                UpdateLoaderChecksEnabled();
                await SearchModsAsync(reset: true);
            };
            Grid.SetColumn(modsTypeBox, 1);

            modsSortBox = new ComboBox { Width = 220, Height = 38 };
            AddItem(modsSortBox, TrM("sortRel"), "relevance");
            AddItem(modsSortBox, TrM("sortTrend"), "downloads");
            AddItem(modsSortBox, TrM("sortFollows"), "follows");
            AddItem(modsSortBox, TrM("sortNew"), "newest");
            AddItem(modsSortBox, TrM("sortUpd"), "updated");
            modsSortBox.SelectedIndex = 1;
            modsSortBox.SelectionChanged += async (_, _) => await SearchModsAsync(reset: true);
            Grid.SetColumn(modsSortBox, 2);

            bar.Children.Add(modsSearchBox);
            bar.Children.Add(modsTypeBox);
            bar.Children.Add(modsSortBox);
            Grid.SetRow(bar, 1);
            modsOverlay.Children.Add(bar);

            modsList = new StackPanel { Spacing = 10 };
            modsMoreButton = new Button
            {
                Content = TrM("more"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(24, 8, 24, 8)
            };
            modsMoreButton.Click += async (_, _) => await SearchModsAsync(reset: false);

            var scrollContent = new StackPanel { Spacing = 12 };
            scrollContent.Children.Add(modsList);
            scrollContent.Children.Add(modsMoreButton);

            var scroll = new ScrollViewer
            {
                Content = scrollContent,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(0, 0, 12, 0)
            };
            Grid.SetRow(scroll, 2);
            modsOverlay.Children.Add(scroll);

            var footer = new Border
            {
                Background = new SolidColorBrush(Panel),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 12, 0, 0)
            };
            var footerStack = new StackPanel { Spacing = 8 };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            row.Children.Add(new TextBlock { Text = TrM("loaders"), Foreground = MutedBrush, VerticalAlignment = VerticalAlignment.Center });

            modsLoaderChecks.Clear();
            string current = SelectedLoader;
            foreach (string l in ModLoaders)
            {
                var cb = new CheckBox
                {
                    Content = l,
                    MinWidth = 0,
                    IsChecked = string.Equals(l, current, StringComparison.OrdinalIgnoreCase)
                };
                cb.Checked += async (_, _) => await SearchModsAsync(reset: true);
                cb.Unchecked += async (_, _) => await SearchModsAsync(reset: true);
                modsLoaderChecks[l] = cb;
                row.Children.Add(cb);
            }

            row.Children.Add(new TextBlock { Text = TrM("gameVersion"), Foreground = MutedBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });

            modsVersionBox = new ComboBox { Width = 170, IsEditable = true, PlaceholderText = TrM("allVersions") };
            var allVersionsItem = new ComboBoxItem { Content = TrM("allVersions"), Tag = "" };
            modsVersionBox.Items.Add(allVersionsItem);

            var addedVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in VersionComboBox.Items)
            {
                if (item is string s && !string.IsNullOrWhiteSpace(s) && addedVersions.Add(s))
                    modsVersionBox.Items.Add(s);
            }

            if (VersionComboBox.SelectedItem is string cur && !string.IsNullOrWhiteSpace(cur))
            {
                if (addedVersions.Add(cur)) modsVersionBox.Items.Add(cur);
                modsVersionBox.SelectedItem = cur;
            }
            else
            {
                modsVersionBox.SelectedItem = allVersionsItem;
            }

            modsVersionBox.SelectionChanged += async (_, _) => await SearchModsAsync(reset: true);
            modsVersionBox.LostFocus += async (_, _) => await SearchModsAsync(reset: true);
            row.Children.Add(modsVersionBox);

            if (builds.Count > 0) row.Children.Add(BuildModsBuildSelector());

            footerStack.Children.Add(row);

            modsProgress = new ProgressBar { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
            modsStatus = new TextBlock { Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap };
            footerStack.Children.Add(modsProgress);
            footerStack.Children.Add(modsStatus);

            footer.Child = footerStack;
            Grid.SetRow(footer, 3);
            modsOverlay.Children.Add(footer);

            modsBuilt = true;
            UpdateLoaderChecksEnabled();
        }

        private static void AddItem(ComboBox box, string text, string tag) =>
            box.Items.Add(new ComboBoxItem { Content = text, Tag = tag });

        private string ModsType => (modsTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "mod";
        private string ModsSort => (modsSortBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "relevance";

        private string? ModsGameVersion
        {
            get
            {
                if (modsVersionBox.SelectedItem is ComboBoxItem cbi && cbi.Tag?.ToString() == "")
                    return null;

                string? v = (modsVersionBox.SelectedItem as string) ?? modsVersionBox.Text;
                if (string.IsNullOrWhiteSpace(v)) return null;

                string trimmed = v.Trim();
                if (string.Equals(trimmed, TrM("allVersions"), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "Все", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "All", StringComparison.OrdinalIgnoreCase))
                    return null;

                return trimmed;
            }
        }

        private string[] ModsLoadersSelected() =>
            ModsType != "mod"
                ? Array.Empty<string>()
                : modsLoaderChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key.ToLowerInvariant()).ToArray();

        private void UpdateLoaderChecksEnabled()
        {
            if (!modsBuilt) return;
            foreach (var cb in modsLoaderChecks.Values) cb.IsEnabled = ModsType == "mod";
        }

        private async Task SearchModsAsync(bool reset)
        {
            if (!modsBuilt || modsOverlay == null) return;

            int token = ++modsSearchToken;
            if (reset)
            {
                modsOffset = 0;
                modsList.Children.Clear();
                modButtons.Clear();
            }
            modsMoreButton.Visibility = Visibility.Collapsed;
            modsStatus.Text = TrM("loading");

            try
            {
                EnsureUserAgent();

                var facets = new List<string[]> { new[] { $"project_type:{ModsType}" } };
                string[] loaders = ModsLoadersSelected();
                if (loaders.Length > 0) facets.Add(loaders.Select(l => $"categories:{l}").ToArray());
                if (ModsGameVersion is string gv) facets.Add(new[] { $"versions:{gv}" });

                string url = $"{ModrinthApi}/search"
                    + $"?query={Uri.EscapeDataString(modsSearchBox.Text ?? "")}"
                    + $"&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}"
                    + $"&index={ModsSort}&limit=20&offset={modsOffset}";

                string json = await http.GetStringAsync(url);
                if (token != modsSearchToken) return;

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                modsTotal = root.GetProperty("total_hits").GetInt32();

                var hits = new List<ModHit>();
                foreach (var h in root.GetProperty("hits").EnumerateArray())
                {
                    hits.Add(new ModHit(
                        h.GetProperty("project_id").GetString()!,
                        h.GetProperty("title").GetString() ?? "",
                        h.GetProperty("author").GetString() ?? "",
                        h.GetProperty("description").GetString() ?? "",
                        h.TryGetProperty("icon_url", out var ic) && ic.ValueKind == JsonValueKind.String ? ic.GetString() : null,
                        h.GetProperty("downloads").GetInt64(),
                        ModsType));
                }

                foreach (var hit in hits) modsList.Children.Add(BuildModCard(hit));
                modsOffset += hits.Count;

                modsMoreButton.Visibility = modsOffset < modsTotal ? Visibility.Visible : Visibility.Collapsed;
                modsStatus.Text = modsTotal == 0 ? TrM("nothing") : string.Format(TrM("found"), modsTotal);
            }
            catch (Exception ex)
            {
                if (token != modsSearchToken) return;
                Log($"[Mods] Поиск: {ex.Message}");
                modsStatus.Text = IsNetworkError(ex) ? TrM("noNet") : string.Format(TrM("failed"), ex.Message);
            }
        }

        private static string FormatCount(long n) =>
            n >= 1_000_000 ? $"{n / 1_000_000.0:0.#}M" : n >= 1_000 ? $"{n / 1_000.0:0.#}K" : n.ToString();

        private UIElement BuildModCard(ModHit hit)
        {
            bool light = IsLightTheme;
            var card = new Border
            {
                Background = new SolidColorBrush(light ? Colors.White : Color.FromArgb(255, 30, 30, 36)),
                BorderBrush = new SolidColorBrush(light ? Color.FromArgb(255, 208, 208, 217) : Color.FromArgb(255, 51, 51, 61)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14)
            };

            card.Tapped += async (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d)
                {
                    for (var cur = d; cur != null; cur = VisualTreeHelper.GetParent(cur))
                        if (cur is Button) return;
                }
                await OpenModDetailsAsync(hit);
            };

            var g = new Grid { ColumnSpacing = 14 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new Border
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(light ? Color.FromArgb(255, 228, 228, 233) : Color.FromArgb(255, 42, 42, 48))
            };
            if (hit.Icon != null && Uri.TryCreate(hit.Icon, UriKind.Absolute, out var iconUri))
            {
                icon.Child = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    Source = new BitmapImage { UriSource = iconUri, DecodePixelWidth = 128 }
                };
            }
            Grid.SetColumn(icon, 0);

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleLine.Children.Add(new TextBlock { Text = hit.Title, FontSize = 16, FontWeight = FontWeights.SemiBold });
            titleLine.Children.Add(new TextBlock { Text = hit.Author, Foreground = MutedBrush, VerticalAlignment = VerticalAlignment.Bottom });
            info.Children.Add(titleLine);
            info.Children.Add(new TextBlock
            {
                Text = hit.Description,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock { Text = "⬇ " + FormatCount(hit.Downloads), Foreground = MutedBrush, FontSize = 12 });
            Grid.SetColumn(info, 1);

            var btn = MakeButton(TrM("download"), accent: true);
            btn.HorizontalAlignment = HorizontalAlignment.Right;
            btn.VerticalAlignment = VerticalAlignment.Center;
            btn.MinWidth = 120;
            btn.Click += async (_, _) => await InstallModFlowAsync(hit, btn);
            var delBtn = MakeDeleteButton(hit);
            btn.Tag = delBtn;
            TrackModButton(hit.Id, btn);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            actions.Children.Add(delBtn);
            actions.Children.Add(btn);
            Grid.SetColumn(actions, 2);

            g.Children.Add(icon);
            g.Children.Add(info);
            g.Children.Add(actions);
            card.Child = g;
            return card;
        }

        private async Task OpenModDetailsAsync(ModHit hit)
        {
            if (modsOverlay == null) return;

            bool light = IsLightTheme;
            Color Bg = light ? Color.FromArgb(255, 244, 244, 247) : Color.FromArgb(255, 19, 19, 22);
            Color Panel = light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 30, 30, 36);
            Color BorderCol = light ? Color.FromArgb(255, 208, 208, 217) : Color.FromArgb(255, 51, 51, 61);

            var detailOverlay = new Grid
            {
                Background = new SolidColorBrush(Bg),
                RequestedTheme = DialogTheme,
                Padding = new Thickness(28, 20, 28, 24),
                Margin = new Thickness(-24, -20, -24, -20)
            };
            Canvas.SetZIndex(detailOverlay, 50);

            Grid.SetRow(detailOverlay, 0);
            Grid.SetRowSpan(detailOverlay, 4);
            detailOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            detailOverlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var topBar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var backBtn = new Button
            {
                Content = TrM("back"),
                Height = 38,
                Padding = new Thickness(16, 0, 16, 0),
                CornerRadius = new CornerRadius(6)
            };
            backBtn.Click += (_, _) =>
            {
                if (modsBusy) { modsStatus.Text = TrM("busy"); return; }
                modsOverlay?.Children.Remove(detailOverlay);
            };
            Grid.SetColumn(backBtn, 0);

            var closeAllBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE711", FontSize = 14 },
                Width = 44,
                Height = 38,
                CornerRadius = new CornerRadius(6)
            };
            closeAllBtn.Click += (_, _) =>
            {
                if (modsBusy) { modsStatus.Text = TrM("busy"); return; }
                CloseModsOverlay();
            };
            Grid.SetColumn(closeAllBtn, 2);

            topBar.Children.Add(backBtn);
            topBar.Children.Add(closeAllBtn);
            Grid.SetRow(topBar, 0);
            detailOverlay.Children.Add(topBar);

            var detailScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 12, 0)
            };
            Grid.SetRow(detailScroll, 1);

            var stack = new StackPanel { Spacing = 18, MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Stretch };
            detailScroll.Content = stack;
            detailOverlay.Children.Add(detailScroll);

            var headerCard = new Border
            {
                Background = new SolidColorBrush(Panel),
                BorderBrush = new SolidColorBrush(BorderCol),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(20)
            };
            var headerGrid = new Grid { ColumnSpacing = 18 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBorder = new Border
            {
                Width = 84,
                Height = 84,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(light ? Color.FromArgb(255, 228, 228, 233) : Color.FromArgb(255, 42, 42, 48))
            };
            if (hit.Icon != null && Uri.TryCreate(hit.Icon, UriKind.Absolute, out var iconUri))
            {
                iconBorder.Child = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    Source = new BitmapImage { UriSource = iconUri, DecodePixelWidth = 168 }
                };
            }
            Grid.SetColumn(iconBorder, 0);

            var titleStack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock { Text = hit.Title, FontSize = 26, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
            titleStack.Children.Add(new TextBlock
            {
                Text = $"{string.Format(TrM("detailAuthor"), hit.Author)}   ·   {string.Format(TrM("detailDownloads"), FormatCount(hit.Downloads))}",
                Foreground = MutedBrush,
                FontSize = 13
            });
            titleStack.Children.Add(new TextBlock { Text = hit.Description, Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(titleStack, 1);

            var detailDownloadBtn = MakeButton(TrM("download"), accent: true);
            detailDownloadBtn.MinWidth = 150;
            detailDownloadBtn.Height = 42;
            detailDownloadBtn.VerticalAlignment = VerticalAlignment.Center;
            detailDownloadBtn.Click += async (_, _) => await InstallModFlowAsync(hit, detailDownloadBtn);
            var detailDeleteBtn = MakeDeleteButton(hit);
            detailDeleteBtn.Height = 42;
            detailDownloadBtn.Tag = detailDeleteBtn;
            TrackModButton(hit.Id, detailDownloadBtn);

            var detailActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center
            };
            detailActions.Children.Add(detailDeleteBtn);
            detailActions.Children.Add(detailDownloadBtn);
            Grid.SetColumn(detailActions, 2);

            headerGrid.Children.Add(iconBorder);
            headerGrid.Children.Add(titleStack);
            headerGrid.Children.Add(detailActions);
            headerCard.Child = headerGrid;
            stack.Children.Add(headerCard);

            var loadingInfo = new TextBlock { Text = TrM("detailLoading"), Foreground = MutedBrush };
            stack.Children.Add(loadingInfo);

            modsOverlay.Children.Add(detailOverlay);

            try
            {
                EnsureUserAgent();
                string json = await http.GetStringAsync($"{ModrinthApi}/project/{hit.Id}");
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : hit.Description;

                var gallery = new List<(string Url, string? Title, string? Desc)>();
                if (root.TryGetProperty("gallery", out var gal))
                {
                    foreach (var img in gal.EnumerateArray())
                    {
                        if (img.TryGetProperty("url", out var u) && u.GetString() is string imgUrl)
                        {
                            string? gTitle = img.TryGetProperty("title", out var gt) && gt.ValueKind == JsonValueKind.String ? gt.GetString() : null;
                            string? gDesc = img.TryGetProperty("description", out var gd) && gd.ValueKind == JsonValueKind.String ? gd.GetString() : null;
                            gallery.Add((imgUrl, gTitle, gDesc));
                        }
                    }
                }

                var versions = await GetProjectVersionsAsync(hit.Id, hit.Type, Array.Empty<string>(), null);
                var uniqueDeps = new Dictionary<string, string>();
                foreach (var v in versions.Take(10))
                {
                    foreach (var dep in v.Deps)
                    {
                        if (dep.ProjectId != null && !uniqueDeps.ContainsKey(dep.ProjectId))
                            uniqueDeps[dep.ProjectId] = dep.Kind;
                    }
                }

                var depTitles = new List<(string Title, string Kind, string Id)>();
                foreach (var kv in uniqueDeps)
                {
                    string depName = await GetProjectTitleAsync(kv.Key);
                    depTitles.Add((depName, kv.Value, kv.Key));
                }

                stack.Children.Remove(loadingInfo);

                var depsCard = new Border
                {
                    Background = new SolidColorBrush(Panel),
                    BorderBrush = new SolidColorBrush(BorderCol),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(20)
                };
                var depsStack = new StackPanel { Spacing = 8 };
                depsStack.Children.Add(new TextBlock { Text = TrM("detailDeps"), FontSize = 18, FontWeight = FontWeights.SemiBold });

                if (depTitles.Count == 0)
                {
                    depsStack.Children.Add(new TextBlock { Text = TrM("detailNoDeps"), Foreground = MutedBrush });
                }
                else
                {
                    foreach (var (dTitle, dKind, dId) in depTitles)
                    {
                        string badge = dKind == "required" ? TrM("required") : TrM("optional");
                        bool depInstalled = IsModInstalled(dId);
                        depsStack.Children.Add(new TextBlock
                        {
                            Text = $"• {dTitle}  ({badge})" + (depInstalled ? $"  ✓ {TrM("detailInstalled")}" : ""),
                            Foreground = !depInstalled && dKind == "required" ? new SolidColorBrush(Color.FromArgb(255, 16, 185, 129)) : MutedBrush,
                            FontWeight = !depInstalled && dKind == "required" ? FontWeights.SemiBold : FontWeights.Normal
                        });
                    }
                }
                depsCard.Child = depsStack;
                stack.Children.Add(depsCard);

                if (gallery.Count > 0)
                {
                    var galCard = new Border
                    {
                        Background = new SolidColorBrush(Panel),
                        BorderBrush = new SolidColorBrush(BorderCol),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(20)
                    };
                    var galOuter = new StackPanel { Spacing = 12 };
                    galOuter.Children.Add(new TextBlock { Text = TrM("detailGallery"), FontSize = 18, FontWeight = FontWeights.SemiBold });

                    var galRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                    foreach (var item in gallery)
                    {
                        if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var uri)) continue;

                        var imgPanel = new StackPanel { Spacing = 4, Width = 320 };
                        var imgBorder = new Border
                        {
                            CornerRadius = new CornerRadius(8),
                            Height = 180,
                            Background = new SolidColorBrush(light ? Color.FromArgb(255, 228, 228, 233) : Color.FromArgb(255, 20, 20, 24)),
                            Child = new Image
                            {
                                Source = new BitmapImage { UriSource = uri, DecodePixelWidth = 640 },
                                Stretch = Stretch.UniformToFill
                            }
                        };
                        imgPanel.Children.Add(imgBorder);

                        if (!string.IsNullOrWhiteSpace(item.Title))
                            imgPanel.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
                        if (!string.IsNullOrWhiteSpace(item.Desc))
                            imgPanel.Children.Add(new TextBlock { Text = item.Desc, Foreground = MutedBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });

                        galRow.Children.Add(imgPanel);
                    }

                    galOuter.Children.Add(new ScrollViewer
                    {
                        Content = galRow,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                    });
                    galCard.Child = galOuter;
                    stack.Children.Add(galCard);
                }

                var bodyCard = new Border
                {
                    Background = new SolidColorBrush(Panel),
                    BorderBrush = new SolidColorBrush(BorderCol),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(20)
                };
                var bodyStack = new StackPanel { Spacing = 10 };
                bodyStack.Children.Add(new TextBlock { Text = TrM("detailDesc"), FontSize = 18, FontWeight = FontWeights.SemiBold });
                bodyStack.Children.Add(new TextBlock
                {
                    Text = CleanMarkdownText(body),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    LineHeight = 22
                });
                bodyCard.Child = bodyStack;
                stack.Children.Add(bodyCard);
            }
            catch (Exception ex)
            {
                loadingInfo.Text = IsNetworkError(ex) ? TrM("noNet") : string.Format(TrM("failed"), ex.Message);
            }
        }

        private static string CleanMarkdownText(string md)
        {
            if (string.IsNullOrWhiteSpace(md)) return "";
            string text = Regex.Replace(md, @"!\[([^\]]*)\]\([^)]+\)", "");
            text = Regex.Replace(text, @"\[([^\]]+)\]\(([^)]+)\)", "$1 ($2)");
            text = Regex.Replace(text, @"<[^>]+>", " ");
            text = Regex.Replace(text, @"\n{3,}", "\n\n");
            return text.Trim();
        }

        private async Task<List<ModVer>> GetProjectVersionsAsync(string projectId, string type, string[] loaders, string? gameVersion)
        {
            var q = new List<string>();
            if (type == "mod" && loaders.Length > 0)
                q.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(loaders)));
            if (gameVersion != null)
                q.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion })));

            string url = $"{ModrinthApi}/project/{projectId}/version" + (q.Count > 0 ? "?" + string.Join("&", q) : "");
            string json = await http.GetStringAsync(url);

            var result = new List<ModVer>();
            using var doc = JsonDocument.Parse(json);
            foreach (var v in doc.RootElement.EnumerateArray())
            {
                var parsed = ParseModVersion(v);
                if (parsed != null) result.Add(parsed);
            }

            if (result.Count == 0 && q.Count > 0)
            {
                string fallbackJson = await http.GetStringAsync($"{ModrinthApi}/project/{projectId}/version");
                using var fallbackDoc = JsonDocument.Parse(fallbackJson);
                foreach (var v in fallbackDoc.RootElement.EnumerateArray())
                {
                    var parsed = ParseModVersion(v);
                    if (parsed != null) result.Add(parsed);
                }
            }

            return result;
        }

        private async Task<ModVer?> GetModVersionByIdAsync(string versionId)
        {
            string json = await http.GetStringAsync($"{ModrinthApi}/version/{versionId}");
            using var doc = JsonDocument.Parse(json);
            return ParseModVersion(doc.RootElement);
        }

        private static ModVer? ParseModVersion(JsonElement v)
        {
            JsonElement? file = null;
            foreach (var f in v.GetProperty("files").EnumerateArray())
            {
                if (f.TryGetProperty("primary", out var p) && p.GetBoolean()) { file = f; break; }
                file ??= f;
            }
            if (file is null) return null;

            string? sha1 = file.Value.TryGetProperty("hashes", out var hs) && hs.TryGetProperty("sha1", out var s1)
                ? s1.GetString() : null;

            var gameVersions = new List<string>();
            if (v.TryGetProperty("game_versions", out var gvs))
            {
                foreach (var gv in gvs.EnumerateArray())
                    if (gv.GetString() is string s) gameVersions.Add(s);
            }

            var loaders = new List<string>();
            if (v.TryGetProperty("loaders", out var lds))
            {
                foreach (var ld in lds.EnumerateArray())
                    if (ld.GetString() is string s) loaders.Add(s);
            }

            var deps = new List<ModDep>();
            if (v.TryGetProperty("dependencies", out var ds))
            {
                foreach (var d in ds.EnumerateArray())
                {
                    string kind = d.GetProperty("dependency_type").GetString() ?? "";
                    if (kind != "required" && kind != "optional") continue;
                    deps.Add(new ModDep(
                        d.TryGetProperty("version_id", out var vi) && vi.ValueKind == JsonValueKind.String ? vi.GetString() : null,
                        d.TryGetProperty("project_id", out var pi) && pi.ValueKind == JsonValueKind.String ? pi.GetString() : null,
                        kind));
                }
            }

            return new ModVer(
                v.GetProperty("id").GetString()!,
                v.GetProperty("project_id").GetString()!,
                v.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                v.TryGetProperty("version_number", out var vn) ? vn.GetString() ?? "" : "",
                file.Value.GetProperty("url").GetString()!,
                file.Value.GetProperty("filename").GetString()!,
                sha1,
                gameVersions,
                loaders,
                deps);
        }

        private async Task<string> GetProjectTitleAsync(string projectId)
        {
            if (modTitleCache.TryGetValue(projectId, out var cached)) return cached;

            try
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync($"{ModrinthApi}/project/{projectId}"));
                string title = doc.RootElement.GetProperty("title").GetString() ?? projectId;
                modTitleCache[projectId] = title;
                return title;
            }
            catch { return projectId; }
        }

        private string ModsTargetDir(string type)
        {
            string dir = ModsDirPath(type);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private async Task<(ModVer Ver, string Loader, string Mc)?> ShowSelectVersionDialogAsync(
            string modTitle, List<ModVer> versions,
            List<(string Loader, string Mc)> free, List<InstalledMod> installed)
        {
            var loaders = free.Select(p => p.Loader)
                              .Distinct(StringComparer.OrdinalIgnoreCase)
                              .OrderBy(l => l, StringComparer.OrdinalIgnoreCase)
                              .ToList();

            var loaderBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 12) };
            loaderBox.Resources["ComboBoxFocusedBorderBrush"] = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));

            var mcBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 0) };
            mcBox.Resources["ComboBoxFocusedBorderBrush"] = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));

            void FillMc()
            {
                string l = loaderBox.SelectedItem as string ?? "";
                mcBox.Items.Clear();

                var list = free
                    .Where(p => string.Equals(p.Loader, l, StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Mc)
                    .Distinct()
                    .OrderByDescending(McVersionKey)
                    .ThenByDescending(v => v, StringComparer.Ordinal);

                foreach (string mc in list) mcBox.Items.Add(mc);
                if (mcBox.Items.Count > 0) mcBox.SelectedIndex = 0;
            }

            loaderBox.SelectionChanged += (_, _) => FillMc();
            foreach (var l in loaders) loaderBox.Items.Add(l);
            if (loaderBox.Items.Count > 0) loaderBox.SelectedIndex = 0;

            var container = new StackPanel { Spacing = 6, Width = 380 };

            if (installed.Count > 0)
            {
                container.Children.Add(new TextBlock
                {
                    Text = string.Format(TrM("installedFor"), DescribeInstalledMods(installed)),
                    Foreground = MutedBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6)
                });
            }

            container.Children.Add(new TextBlock { Text = TrM("loaderLabel"), FontWeight = FontWeights.SemiBold });
            container.Children.Add(loaderBox);
            container.Children.Add(new TextBlock { Text = TrM("mcVersionLabel"), FontWeight = FontWeights.SemiBold });
            container.Children.Add(mcBox);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = string.Format(TrM("selectVerTitle"), modTitle),
                Content = container,
                PrimaryButtonText = TrM("download"),
                CloseButtonText = TrM("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };

            dialog.Resources["AccentButtonBackground"] = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 14, 165, 115));
            dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(255, 12, 143, 100));

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return null;

            string selectedLoader = loaderBox.SelectedItem as string ?? "";
            string selectedMc = mcBox.SelectedItem as string ?? "";

            var matched = versions.FirstOrDefault(v =>
                ModListMatches(v.Loaders, selectedLoader) && ModListMatches(v.GameVersions, selectedMc))
                ?? versions[0];

            return (matched, selectedLoader, selectedMc);
        }

        private async Task InstallModFlowAsync(ModHit hit, Button button)
        {
            if (IsProjectDownloading(hit.Id))
            {
                modsStatus.Text = TrD("alreadyDl");
                ShowDownloadsFlyout();
                return;
            }

            if (modsBusy) { modsStatus.Text = TrM("busy"); return; }
            modsBusy = true;
            button.IsEnabled = false;

            try
            {
                if (builds.Count > 0)
                {
                    string? targetRoot = await PickModsTargetAsync(hit);
                    if (targetRoot == null) return;
                    if (!SamePath(targetRoot, ModsRoot)) SetModsRoot(targetRoot);
                }

                EnsureUserAgent();
                string dir = ModsTargetDir(hit.Type);

                modsStatus.Text = TrM("loading");
                var versions = await GetProjectVersionsAsync(hit.Id, hit.Type, Array.Empty<string>(), null);
                if (versions.Count == 0)
                {
                    modsStatus.Text = TrM("noFile");
                    return;
                }

                await SyncInstalledFromDiskAsync();

                var free = GetFreePairs(hit.Id, versions);
                if (free.Count == 0)
                {
                    modsStatus.Text = TrM("allInstalled");
                    RefreshInstalledButtons();
                    return;
                }

                var selected = await ShowSelectVersionDialogAsync(hit.Title, versions, free, InstalledFor(hit.Id));
                if (selected == null)
                {
                    modsStatus.Text = "";
                    return;
                }

                var (main, chosenLoader, chosenMc) = selected.Value;

                string[] depLoaders = chosenLoader == "" ? Array.Empty<string>() : new[] { chosenLoader.ToLowerInvariant() };
                string? depGv = chosenMc == "" ? null : chosenMc;

                var queue = new List<(ModVer Ver, bool Required, string Title)>();
                if (hit.Type == "mod")
                    await CollectDependenciesAsync(main, depLoaders, depGv, dir, queue,
                        new HashSet<string> { main.ProjectId }, depth: 0);

                var chosen = new List<ModVer>();
                if (queue.Count > 0)
                {
                    var picked = await ShowDependenciesDialogAsync(hit.Title, queue);
                    if (picked == null)
                    {
                        modsStatus.Text = "";
                        return;
                    }
                    chosen.AddRange(picked);
                }

                var titles = queue.GroupBy(q => q.Ver.ProjectId).ToDictionary(g => g.Key, g => g.First().Title);

                var all = new List<ModVer> { main };
                all.AddRange(chosen);

                var files = all.Select(ver =>
                {
                    bool isMain = ver.ProjectId == main.ProjectId;
                    return new ModFile(ver,
                        isMain ? hit.Title : titles.GetValueOrDefault(ver.ProjectId, ver.Title),
                        isMain ? hit.Type : "mod",
                        dir);
                }).ToList();

                StartModDownload(hit, files, $"{chosenLoader} {chosenMc}".Trim());
                modsStatus.Text = string.Format(TrD("queued"), hit.Title);
                RefreshInstalledButtons();
            }
            catch (Exception ex)
            {
                Log($"[Mods] Установка {hit.Title}: {ex}");
                modsStatus.Text = IsNetworkError(ex) ? TrM("noNet") : string.Format(TrM("failed"), ex.Message);
            }
            finally
            {
                SaveInstalledMods();
                modsProgress.Visibility = Visibility.Collapsed;
                button.IsEnabled = true;
                modsBusy = false;
            }
        }

        private async Task CollectDependenciesAsync(
            ModVer parent, string[] loaders, string? gv, string dir,
            List<(ModVer Ver, bool Required, string Title)> result,
            HashSet<string> seen, int depth)
        {
            if (depth > 4) return;

            string loader = loaders.FirstOrDefault() ?? "";
            string mc = gv ?? "";

            foreach (var dep in parent.Deps)
            {
                try
                {
                    if (dep.ProjectId != null && IsInstalledFor(dep.ProjectId, loader, mc))
                    {
                        Log($"[Mods] Зависимость уже установлена: {dep.ProjectId}");
                        continue;
                    }

                    ModVer? ver = null;
                    if (dep.VersionId != null)
                        ver = await GetModVersionByIdAsync(dep.VersionId);
                    else if (dep.ProjectId != null)
                        ver = (await GetProjectVersionsAsync(dep.ProjectId, "mod", loaders, gv)).FirstOrDefault();

                    if (ver == null || !seen.Add(ver.ProjectId)) continue;
                    if (IsInstalledFor(ver.ProjectId, loader, mc)) continue;
                    if (FileOk(System.IO.Path.Combine(dir, ver.FileName))) continue;

                    string title = await GetProjectTitleAsync(ver.ProjectId);
                    result.Add((ver, dep.Kind == "required", title));

                    if (dep.Kind == "required")
                        await CollectDependenciesAsync(ver, loaders, gv, dir, result, seen, depth + 1);
                }
                catch (Exception ex)
                {
                    Log($"[Mods] Зависимость {dep.ProjectId ?? dep.VersionId}: {ex.Message}");
                }
            }
        }

        private async Task<List<ModVer>?> ShowDependenciesDialogAsync(
            string modTitle, List<(ModVer Ver, bool Required, string Title)> deps)
        {
            var checks = new List<(CheckBox Box, ModVer Ver)>();
            var list = new StackPanel { Spacing = 6 };

            list.Children.Add(new TextBlock
            {
                Text = string.Format(TrM("depsText"), modTitle),
                TextWrapping = TextWrapping.Wrap,
                Foreground = MutedBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });

            foreach (var (ver, required, title) in deps)
            {
                var cb = new CheckBox
                {
                    IsChecked = required,
                    Content = $"{title}  ({ver.VersionNumber}) · {(required ? TrM("required") : TrM("optional"))}"
                };
                checks.Add((cb, ver));
                list.Children.Add(cb);
            }

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = TrM("depsTitle"),
                Content = new ScrollViewer { Content = list, MaxHeight = 360, Width = 420 },
                PrimaryButtonText = TrM("install"),
                CloseButtonText = TrM("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };

            dialog.Resources["AccentButtonBackground"] = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 14, 165, 115));
            dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(255, 12, 143, 100));

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return null;

            return checks.Where(c => c.Box.IsChecked == true).Select(c => c.Ver).ToList();
        }

        private static async Task<bool> Sha1MatchesAsync(string file, string expected)
        {
            await using var fs = File.OpenRead(file);
            byte[] hash = await SHA1.HashDataAsync(fs);
            return string.Equals(Convert.ToHexString(hash), expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}