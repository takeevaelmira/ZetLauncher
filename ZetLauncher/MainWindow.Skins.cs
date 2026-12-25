using CmlLib.Core.Auth;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private const string SkinServerUrl = "https://zetlauncher-skins.khanzhynmuslim.workers.dev";

        private static string SkinServer => SkinServerUrl.TrimEnd('/');

        private Grid? skinsOverlay;
        private WebView2? skinsWebView;
        private bool skinsPageReady;

        private byte[]? previewPng;
        private bool previewSlim;
        private string previewName = "";
        private string? pendingPreviewScript;

        private byte[]? mySkinPng;
        private bool mySkinSlim;

        private int skinPage;
        private bool skinHasMore;
        private bool skinLoading;
        private int skinSearchVersion;
        private readonly Dictionary<string, byte[]> skinTextureCache = new();
        private Border? selectedSkinCard;

        private VariableSizedWrapGrid skinGrid = null!;
        private ScrollViewer skinScroll = null!;
        private TextBox skinNick = null!;
        private Button skinNickBtn = null!;
        private TextBlock skinStatus = null!;
        private TextBlock skinWorn = null!;
        private TextBlock skinPreviewLabel = null!;
        private Button skinApplyBtn = null!;
        private Button skinResetBtn = null!;
        private Button skinMoreBtn = null!;
        private StackPanel skinNoWebPanel = null!;
        private Grid skinStage = null!;

        private string skinAppliedNick = "";

        private static readonly Dictionary<string, (string Ru, string En)> SkinStrings = new()
        {
            ["title"] = ("Скины", "Skins"),
            ["worn"] = ("Сейчас надет: {0}", "Wearing: {0}"),
            ["preview"] = ("Просмотр: {0}", "Preview: {0}"),
            ["apply"] = ("Применить", "Apply"),
            ["reset"] = ("Сбросить скин", "Reset skin"),
            ["upload"] = ("Загрузить из файла...", "Upload from file..."),
            ["nickPlaceholder"] = ("Ник игрока, чей скин повторить", "Nickname of the player to copy"),
            ["more"] = ("Показать ещё", "Show more"),
            ["empty"] = ("Каталог пуст", "The catalog is empty"),
            ["offline"] = ("Нет связи с сервером скинов", "Can't reach the skin server"),
            ["applying"] = ("Применяем...", "Applying..."),
            ["applied"] = ("Скин применён. В игре он появится при следующем запуске.", "Skin applied. It will show up in the game on next launch."),
            ["applyFail"] = ("Не удалось применить: {0}", "Couldn't apply: {0}"),
            ["badFile"] = ("Нужен PNG-скин размером 64×64 или 64×32", "A PNG skin of 64×64 or 64×32 is required"),
            ["nickChanged"] = ("Ник изменился. Нажмите «Применить», чтобы скин работал и под новым ником.", "Nickname changed. Press Apply so the skin works under the new nickname."),
            ["standard"] = ("стандартный", "default"),
            ["custom"] = ("ваш", "yours"),
            ["noWeb"] = ("Для 3D-просмотра нужны дополнительные элементы.", "3D preview needs the extra components."),
            ["slimYes"] = ("тонкие руки", "slim arms"),
            ["slimNo"] = ("обычные руки", "classic arms"),
            ["fromCatalog"] = ("скин из каталога", "catalog skin"),
            ["catalogLoading"] = ("Загружаем каталог... (при первом запуске это занимает немного времени)", "Loading the catalog... (the first launch takes a moment)"),
            ["nickBad"] = ("Ник: от 3 до 16 символов, только латиница, цифры и _", "Nickname: 3 to 16 characters, Latin letters, digits and _"),
            ["nickLooking"] = ("Ищем игрока...", "Looking up the player..."),
            ["nickNotFound"] = ("Игрок с таким ником не найден", "No player with this nickname was found"),
            ["nickNoSkin"] = ("У этого игрока стандартный скин, повторять нечего", "This player has a default skin, nothing to copy"),
            ["nickRateLimit"] = ("Не удалось получить скин: Mojang временно ограничивает запросы с вашего адреса. Попробуйте позже.", "Couldn't get the skin: Mojang is temporarily rate-limiting requests from your address. Try again later."),
        };

        private static string TrS(string key) =>
            SkinStrings.TryGetValue(key, out var s) ? (langSetting == "en" ? s.En : s.Ru) : key;

        private void InitSkins()
        {
            SkinsButtonText.Text = TrS("title");
        }

        private void SkinsButton_Click(object sender, RoutedEventArgs e) => _ = ShowSkinsAsync();

        private static string MySkinFile => System.IO.Path.Combine(ConfigDir, "my_skin.png");
        private static string MySkinMetaFile => System.IO.Path.Combine(ConfigDir, "my_skin.json");

        private static string OfflineUuid(string name)
        {
            byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
            hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
            hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private bool IsSkinAppliedForCurrentNick() =>
            LoggedIn && SkinServer != "" && skinAppliedNick != ""
            && string.Equals(skinAppliedNick, playerName, StringComparison.OrdinalIgnoreCase);

        private async Task ShowSkinsAsync()
        {
            if (skinsOverlay != null) return;
            if (!await RequireAccountAsync()) return;

            if (panelOpen) SetSidePanelOpen(false);
            BuildSkinsOverlay();
            RootGrid.Children.Add(skinsOverlay!);

            await InitSkinsWebViewAsync();
            await LoadMySkinAsync();
            await LoadCatalogAsync(reset: true);
        }

        private void CloseSkinsOverlay()
        {
            if (skinsOverlay == null) return;

            RootGrid.Children.Remove(skinsOverlay);
            try { skinsWebView?.Close(); } catch { }
            skinsWebView = null;
            skinsOverlay = null;
            skinsPageReady = false;
            selectedSkinCard = null;
            pendingPreviewScript = null;
        }

        private void BuildSkinsOverlay()
        {
            bool light = IsLightTheme;
            var bg = new SolidColorBrush(light ? Color.FromArgb(255, 242, 242, 245) : Color.FromArgb(255, 30, 30, 36));
            var card = new SolidColorBrush(light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 42, 42, 48));

            skinsOverlay = new Grid { Background = bg, RequestedTheme = DialogTheme, Padding = new Thickness(24, 20, 24, 24) };
            Canvas.SetZIndex(skinsOverlay, 45);
            skinsOverlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            skinsOverlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 16) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = TrS("title"),
                FontSize = 26,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            var close = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 14 }, Width = 44, Height = 38 };
            close.Click += (_, _) => CloseSkinsOverlay();
            Grid.SetColumn(close, 1);
            header.Children.Add(close);
            Grid.SetRow(header, 0);
            skinsOverlay.Children.Add(header);

            var body = new Grid { ColumnSpacing = 20 };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 300 });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            Grid.SetRow(body, 1);
            skinsOverlay.Children.Add(body);

            var left = new Border { CornerRadius = new CornerRadius(12), Background = card, Padding = new Thickness(16) };
            var leftGrid = new Grid { RowSpacing = 12 };
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.Child = leftGrid;

            skinStage = new Grid();
            skinNoWebPanel = new StackPanel
            {
                Spacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            skinNoWebPanel.Children.Add(new TextBlock
            {
                Text = TrS("noWeb"),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Foreground = MutedBrush
            });
            var installBtn = MakeButton(Tr("installExtras"), accent: true);
            installBtn.Click += async (_, _) =>
            {
                await InstallWebFlowAsync();
                if (skinsOverlay != null && WebInstalled)
                {
                    await InitSkinsWebViewAsync();
                    await LoadMySkinAsync();
                }
            };
            skinNoWebPanel.Children.Add(installBtn);
            skinStage.Children.Add(skinNoWebPanel);
            Grid.SetRow(skinStage, 0);
            leftGrid.Children.Add(skinStage);

            var info = new StackPanel { Spacing = 8 };
            skinWorn = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            skinPreviewLabel = new TextBlock { Foreground = MutedBrush, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            skinStatus = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush };

            skinApplyBtn = MakeButton(TrS("apply"), accent: true);
            skinApplyBtn.IsEnabled = false;
            skinApplyBtn.Click += async (_, _) => await ApplyPreviewSkinAsync();

            var uploadBtn = MakeButton(TrS("upload"), accent: false);
            uploadBtn.Click += async (_, _) => await PickSkinFileAsync();

            skinResetBtn = MakeButton(TrS("reset"), accent: false);
            skinResetBtn.Click += async (_, _) => await ResetSkinAsync();

            info.Children.Add(skinWorn);
            info.Children.Add(skinPreviewLabel);
            info.Children.Add(skinApplyBtn);
            info.Children.Add(uploadBtn);
            info.Children.Add(skinResetBtn);
            info.Children.Add(skinStatus);

            var nickRow = new Grid { ColumnSpacing = 8 };
            nickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            skinNick = new TextBox
            {
                PlaceholderText = TrS("nickPlaceholder"),
                Height = 40,
                MaxLength = 16,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            skinNick.KeyDown += async (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) await CopyPlayerSkinAsync();
            };
            nickRow.Children.Add(skinNick);

            skinNickBtn = MakeButton("", accent: true);
            skinNickBtn.Content = new FontIcon { Glyph = "\uE73E", FontSize = 16 };
            skinNickBtn.Width = 48;
            skinNickBtn.Height = 40;
            skinNickBtn.Padding = new Thickness(0);
            skinNickBtn.Click += async (_, _) => await CopyPlayerSkinAsync();
            Grid.SetColumn(skinNickBtn, 1);
            nickRow.Children.Add(skinNickBtn);

            info.Children.Add(nickRow);
            Grid.SetRow(info, 1);
            leftGrid.Children.Add(info);

            Grid.SetColumn(left, 0);
            body.Children.Add(left);

            var right = new Grid();

            skinGrid = new VariableSizedWrapGrid
            {
                Orientation = Orientation.Horizontal,
                ItemWidth = 132,
                ItemHeight = 226,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            skinMoreBtn = MakeButton(TrS("more"), accent: false);
            skinMoreBtn.Visibility = Visibility.Collapsed;
            skinMoreBtn.Margin = new Thickness(0, 8, 0, 8);
            skinMoreBtn.Click += async (_, _) => await LoadCatalogAsync(reset: false);

            var listStack = new StackPanel { Spacing = 4 };
            listStack.Children.Add(skinGrid);
            listStack.Children.Add(skinMoreBtn);

            skinScroll = new ScrollViewer
            {
                Content = listStack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            skinScroll.ViewChanged += async (_, _) =>
            {
                if (skinHasMore && !skinLoading && skinScroll.ScrollableHeight > 0
                    && skinScroll.VerticalOffset >= skinScroll.ScrollableHeight - 240)
                    await LoadCatalogAsync(reset: false);
            };
            right.Children.Add(skinScroll);

            Grid.SetColumn(right, 1);
            body.Children.Add(right);

            UpdateSkinTexts();
        }

        private void UpdateSkinTexts()
        {
            string kind = IsSkinAppliedForCurrentNick() ? TrS("custom") : TrS("standard");
            skinWorn.Text = string.Format(TrS("worn"), $"{playerName} ({kind})");

            bool previewing = previewPng != null && (mySkinPng == null || !previewPng.AsSpan().SequenceEqual(mySkinPng));
            skinPreviewLabel.Text = previewing
                ? string.Format(TrS("preview"), previewName) + " · " + (previewSlim ? TrS("slimYes") : TrS("slimNo"))
                : "";
            skinApplyBtn.IsEnabled = previewing && SkinServer != "" && LoggedIn;
            skinResetBtn.Visibility = IsSkinAppliedForCurrentNick() ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task InitSkinsWebViewAsync()
        {
            if (skinsOverlay == null) return;

            if (!WebInstalled)
            {
                skinNoWebPanel.Visibility = Visibility.Visible;
                return;
            }
            skinNoWebPanel.Visibility = Visibility.Collapsed;

            try
            {
                WriteSkinsPage();

                var web = new WebView2 { DefaultBackgroundColor = Colors.Transparent };
                skinsWebView = web;
                skinStage.Children.Add(web);

                await web.EnsureCoreWebView2Async();
                var core = web.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.SetVirtualHostNameToFolderMapping(WebHost, ExtrasDir, CoreWebView2HostResourceAccessKind.Allow);
                core.WebMessageReceived += OnSkinsWebMessage;
                core.Navigate($"https://{WebHost}/skins.html");
            }
            catch (Exception ex)
            {
                Log($"[Skins] Не удалось запустить 3D-просмотр: {ex.Message}");
            }
        }

        private void OnSkinsWebMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string msg = e.TryGetWebMessageAsString();

            if (msg == "ready")
            {
                skinsPageReady = true;
                if (pendingPreviewScript != null)
                {
                    _ = sender.ExecuteScriptAsync(pendingPreviewScript);
                    pendingPreviewScript = null;
                }
            }
            else if (msg.StartsWith("slim:"))
            {
                previewSlim = msg == "slim:true";
                if (skinsOverlay != null) UpdateSkinTexts();
            }
        }

        private void ShowOnModel(byte[] png, string hint)
        {
            string dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
            string script = $"previewSkin({JsonSerializer.Serialize(dataUrl)},{JsonSerializer.Serialize(hint)})";

            if (skinsPageReady && skinsWebView?.CoreWebView2 != null)
                _ = skinsWebView.CoreWebView2.ExecuteScriptAsync(script);
            else
                pendingPreviewScript = script;
        }

        private async Task LoadMySkinAsync()
        {
            mySkinPng = null;
            mySkinSlim = false;

            try
            {
                if (File.Exists(MySkinFile))
                {
                    mySkinPng = await File.ReadAllBytesAsync(MySkinFile);
                    if (File.Exists(MySkinMetaFile))
                    {
                        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(MySkinMetaFile));
                        mySkinSlim = doc.RootElement.TryGetProperty("slim", out var s) && s.GetBoolean();
                    }
                }
                else
                {
                    string? version = ResolveSkinVersion();
                    if (version != null)
                    {
                        var (png, slim) = await LoadVanillaSkinFromJarAsync(version);
                        mySkinPng = png;
                        mySkinSlim = slim;
                    }

                    if (mySkinPng == null)
                    {
                        var (cached, cachedSlim) = await LoadCachedMojangSkinAsync();
                        mySkinPng = cached;
                        mySkinSlim = cachedSlim;
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"[Skins] Не удалось загрузить текущий скин: {ex.Message}");
            }

            if (skinsOverlay == null) return;

            if (mySkinPng != null)
            {
                previewPng = mySkinPng;
                previewSlim = mySkinSlim;
                previewName = playerName;
                ShowOnModel(mySkinPng, mySkinSlim ? "slim" : "classic");
            }

            if (File.Exists(MySkinFile) && SkinServer != "" && !IsSkinAppliedForCurrentNick() && mySkinPng != null)
            {
                mySkinPng = null;
                skinStatus.Text = TrS("nickChanged");
            }

            UpdateSkinTexts();
        }

        private const string SkinDbRepo = "dinhero21/minecraft-skin-db";
        private const string SkinDbBranch = "main";
        private const int SkinPageSize = 24;

        private static string SkinDbIndexFile => System.IO.Path.Combine(ConfigDir, "skindb_index.txt");

        private List<string>? skinDbIndex;
        private readonly SemaphoreSlim skinDownloadGate = new(6);

        private static async Task<List<string>> DownloadSkinDbIndexAsync()
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{SkinDbRepo}/git/trees/{SkinDbBranch}?recursive=1");
            req.Headers.UserAgent.ParseAdd("ZetLauncher");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);

            var result = new List<string>();
            foreach (var entry in doc.RootElement.GetProperty("tree").EnumerateArray())
            {
                if (entry.GetProperty("type").GetString() != "blob") continue;
                string? p = entry.GetProperty("path").GetString();
                if (p != null && p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) result.Add(p);
            }
            return result;
        }

        private async Task<List<string>?> EnsureSkinDbIndexAsync()
        {
            if (skinDbIndex != null) return skinDbIndex;

            List<string>? cached = null;
            bool fresh = false;
            try
            {
                if (File.Exists(SkinDbIndexFile))
                {
                    cached = (await File.ReadAllLinesAsync(SkinDbIndexFile)).Where(l => l.Length > 0).ToList();
                    fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(SkinDbIndexFile) < TimeSpan.FromDays(30);
                }
            }
            catch (Exception ex)
            {
                Log($"[Skins] Кеш каталога: {ex.Message}");
                cached = null;
            }

            List<string>? list = cached is { Count: > 0 } && fresh ? cached : null;

            if (list == null)
            {
                try
                {
                    var downloaded = await Task.Run(() => DownloadSkinDbIndexAsync());
                    if (downloaded.Count > 0)
                    {
                        list = downloaded;
                        try
                        {
                            Directory.CreateDirectory(ConfigDir);
                            await File.WriteAllLinesAsync(SkinDbIndexFile, downloaded);
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    Log($"[Skins] Список скинов: {ex.Message}");
                }
            }

            list ??= cached is { Count: > 0 } ? cached : null;
            if (list == null) return null;

            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = Random.Shared.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }

            return skinDbIndex = list;
        }

        private async Task LoadCatalogAsync(bool reset)
        {
            if (skinsOverlay == null) return;

            if (reset)
            {
                skinSearchVersion++;
                skinPage = 0;
                skinGrid.Children.Clear();
                selectedSkinCard = null;
                skinHasMore = false;
            }
            else if (skinLoading || !skinHasMore)
            {
                return;
            }

            int version = skinSearchVersion;
            skinLoading = true;
            skinMoreBtn.Visibility = Visibility.Collapsed;

            try
            {
                if (skinDbIndex == null) skinStatus.Text = TrS("catalogLoading");

                var index = await EnsureSkinDbIndexAsync();
                if (version != skinSearchVersion || skinsOverlay == null) return;

                if (index == null)
                {
                    skinStatus.Text = TrS("offline");
                    return;
                }

                skinStatus.Text = "";
                int start = skinPage * SkinPageSize;
                if (start < index.Count)
                {
                    foreach (string path in index.GetRange(start, Math.Min(SkinPageSize, index.Count - start)))
                        skinGrid.Children.Add(BuildSkinCard(path));
                }

                skinHasMore = start + SkinPageSize < index.Count;
                skinPage++;
                if (skinGrid.Children.Count == 0) skinStatus.Text = TrS("empty");
            }
            catch (Exception ex)
            {
                Log($"[Skins] Каталог: {ex.Message}");
                if (version == skinSearchVersion && skinsOverlay != null) skinStatus.Text = TrS("offline");
            }
            finally
            {
                skinLoading = false;
                if (skinsOverlay != null)
                    skinMoreBtn.Visibility = skinHasMore ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async Task<byte[]> GetCatalogTextureAsync(string path)
        {
            if (skinTextureCache.TryGetValue(path, out var cached)) return cached;

            await skinDownloadGate.WaitAsync();
            try
            {
                if (skinTextureCache.TryGetValue(path, out cached)) return cached;

                byte[] png = await http.GetByteArrayAsync(
                    $"https://raw.githubusercontent.com/{SkinDbRepo}/{SkinDbBranch}/{path}");
                if (!IsValidSkinPng(png)) throw new InvalidDataException("не скин");

                skinTextureCache[path] = png;
                return png;
            }
            finally
            {
                skinDownloadGate.Release();
            }
        }

        private Border BuildSkinCard(string path)
        {
            bool light = IsLightTheme;
            var normal = new SolidColorBrush(light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 42, 42, 48));
            var hover = new SolidColorBrush(light ? Color.FromArgb(255, 232, 232, 238) : Color.FromArgb(255, 54, 54, 62));

            var image = new Image { Height = 190, Stretch = Stretch.Uniform };

            var cardBorder = new Border
            {
                Margin = new Thickness(4),
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(10),
                Background = normal,
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = image
            };

            cardBorder.PointerEntered += (_, _) => { if (cardBorder != selectedSkinCard) cardBorder.Background = hover; };
            cardBorder.PointerExited += (_, _) => { if (cardBorder != selectedSkinCard) cardBorder.Background = normal; };
            cardBorder.Tapped += async (_, _) =>
            {
                if (selectedSkinCard != null)
                {
                    selectedSkinCard.BorderBrush = new SolidColorBrush(Colors.Transparent);
                    selectedSkinCard.Background = normal;
                }
                selectedSkinCard = cardBorder;
                cardBorder.BorderBrush = GreenBrush;

                await PreviewCatalogSkinAsync(path);
            };

            _ = FillSkinCardAsync(image, path);
            return cardBorder;
        }

        private async Task FillSkinCardAsync(Image image, string path)
        {
            try
            {
                byte[] png = await GetCatalogTextureAsync(path);
                var bitmap = await RenderSkinFrontAsync(png);
                if (skinsOverlay != null) image.Source = bitmap;
            }
            catch (Exception ex)
            {
                Log($"[Skins] Превью {path}: {ex.Message}");
            }
        }

        private async Task PreviewCatalogSkinAsync(string path)
        {
            try
            {
                byte[] png = await GetCatalogTextureAsync(path);
                if (skinsOverlay == null) return;

                previewPng = png;
                previewName = TrS("fromCatalog");
                previewSlim = false;
                skinStatus.Text = "";
                ShowOnModel(png, "auto");
                UpdateSkinTexts();
            }
            catch (Exception ex)
            {
                Log($"[Skins] Не удалось загрузить скин {path}: {ex.Message}");
                if (skinsOverlay != null) skinStatus.Text = TrS("offline");
            }
        }

        private static async Task<WriteableBitmap> RenderSkinFrontAsync(byte[] png)
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(stream);
            int w = (int)decoder.PixelWidth, h = (int)decoder.PixelHeight;
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            byte[] px = pixelData.DetachPixelData();

            int s = Math.Max(1, w / 64);
            bool legacy = h < w;

            bool slim = !legacy;
            if (slim)
            {
                foreach (var (ax, ay, aw0, ah0) in new[] { (50, 16, 2, 4), (54, 20, 2, 12), (42, 48, 2, 4), (46, 52, 2, 12) })
                {
                    for (int y = ay * s; y < (ay + ah0) * s && slim; y++)
                        for (int x = ax * s; x < (ax + aw0) * s; x++)
                            if (px[(y * w + x) * 4 + 3] != 0) { slim = false; break; }
                    if (!slim) break;
                }
            }
            int arm = slim ? 3 : 4;

            byte[] canvas = new byte[16 * 32 * 4];

            void Put(int sx, int sy, int pw, int ph, int dx, int dy, bool flip = false)
            {
                for (int y = 0; y < ph; y++)
                {
                    for (int x = 0; x < pw; x++)
                    {
                        int srcX = sx + (flip ? pw - 1 - x : x);
                        int si = (((sy + y) * s) * w + srcX * s) * 4;
                        byte sa = px[si + 3];
                        if (sa == 0) continue;

                        int di = ((dy + y) * 16 + dx + x) * 4;
                        if (sa == 255)
                        {
                            canvas[di] = px[si]; canvas[di + 1] = px[si + 1]; canvas[di + 2] = px[si + 2]; canvas[di + 3] = 255;
                            continue;
                        }

                        float a = sa / 255f, da = canvas[di + 3] / 255f, oa = a + da * (1 - a);
                        for (int c = 0; c < 3; c++)
                            canvas[di + c] = (byte)((px[si + c] * a + canvas[di + c] * da * (1 - a)) / oa);
                        canvas[di + 3] = (byte)(oa * 255);
                    }
                }
            }

            Put(4, 20, 4, 12, 4, 20);
            if (legacy) Put(4, 20, 4, 12, 8, 20, flip: true);
            else Put(20, 52, 4, 12, 8, 20);
            Put(20, 20, 8, 12, 4, 8);
            Put(44, 20, arm, 12, 4 - arm, 8);
            if (legacy) Put(44, 20, arm, 12, 12, 8, flip: true);
            else Put(36, 52, arm, 12, 12, 8);
            Put(8, 8, 8, 8, 4, 0);

            if (!legacy)
            {
                Put(4, 36, 4, 12, 4, 20);
                Put(4, 52, 4, 12, 8, 20);
                Put(20, 36, 8, 12, 4, 8);
                Put(44, 36, arm, 12, 4 - arm, 8);
                Put(52, 52, arm, 12, 12, 8);
            }
            Put(40, 8, 8, 8, 4, 0);

            const int scale = 8;
            var bitmap = new WriteableBitmap(16 * scale, 32 * scale);
            byte[] output = new byte[16 * scale * 32 * scale * 4];
            for (int y = 0; y < 32 * scale; y++)
            {
                for (int x = 0; x < 16 * scale; x++)
                {
                    int si = ((y / scale) * 16 + x / scale) * 4;
                    int di = (y * 16 * scale + x) * 4;
                    byte a = canvas[si + 3];
                    output[di] = (byte)(canvas[si] * a / 255);
                    output[di + 1] = (byte)(canvas[si + 1] * a / 255);
                    output[di + 2] = (byte)(canvas[si + 2] * a / 255);
                    output[di + 3] = a;
                }
            }

            using (var pixels = bitmap.PixelBuffer.AsStream())
                pixels.Write(output, 0, output.Length);
            bitmap.Invalidate();
            return bitmap;
        }

        private async Task<string?> LookupPlayerUuidAsync(string nick, CancellationToken ct)
        {
            foreach (string url in new[]
            {
                $"https://api.mojang.com/users/profiles/minecraft/{nick}",
                $"https://api.minecraftservices.com/minecraft/profile/lookup/name/{nick}"
            })
            {
                try
                {
                    using var r = await http.GetAsync(url, ct);
                    if (r.StatusCode == System.Net.HttpStatusCode.NoContent || r.StatusCode == System.Net.HttpStatusCode.NotFound)
                        return "";
                    if (!r.IsSuccessStatusCode)
                    {
                        Log($"[Skins] {url} ответил {(int)r.StatusCode}");
                        continue;
                    }

                    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
                    string? id = doc.RootElement.GetProperty("id").GetString();
                    if (!string.IsNullOrEmpty(id)) return id;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log($"[Skins] {url}: {ex.Message}");
                }
            }
            return null;
        }

        private async Task CopyPlayerSkinAsync()
        {
            if (skinsOverlay == null) return;

            string nick = skinNick.Text.Trim();
            if (!Regex.IsMatch(nick, "^[A-Za-z0-9_]{3,16}$"))
            {
                skinStatus.Text = TrS("nickBad");
                return;
            }

            skinNickBtn.IsEnabled = false;
            skinStatus.Text = TrS("nickLooking");

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

                string? id = await LookupPlayerUuidAsync(nick, cts.Token);
                if (id == "") { SetSkinStatus(TrS("nickNotFound")); return; }
                if (id == null) { SetSkinStatus(TrS("nickRateLimit")); return; }

                byte[]? png = null;
                bool? slim = null;
                bool noSkin = false;

                try
                {
                    using var r = await http.GetAsync($"https://sessionserver.mojang.com/session/minecraft/profile/{id}", cts.Token);
                    if (r.IsSuccessStatusCode && r.StatusCode != System.Net.HttpStatusCode.NoContent)
                    {
                        string? skinUrl = null;
                        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
                        foreach (var prop in doc.RootElement.GetProperty("properties").EnumerateArray())
                        {
                            if (prop.GetProperty("name").GetString() != "textures") continue;

                            string json = Encoding.UTF8.GetString(Convert.FromBase64String(prop.GetProperty("value").GetString() ?? ""));
                            using var tex = JsonDocument.Parse(json);
                            if (tex.RootElement.TryGetProperty("textures", out var textures)
                                && textures.TryGetProperty("SKIN", out var skin))
                            {
                                skinUrl = skin.GetProperty("url").GetString();
                                slim = skin.TryGetProperty("metadata", out var meta)
                                       && meta.TryGetProperty("model", out var model)
                                       && model.GetString() == "slim";
                            }
                        }

                        if (skinUrl == null)
                        {
                            noSkin = true;
                        }
                        else if (Uri.TryCreate(skinUrl, UriKind.Absolute, out var uri)
                                 && uri.Host.Equals("textures.minecraft.net", StringComparison.OrdinalIgnoreCase))
                        {
                            byte[] data = await http.GetByteArrayAsync(uri, cts.Token);
                            if (IsValidSkinPng(data)) png = data;
                        }
                    }
                    else
                    {
                        Log($"[Skins] Сервер сессий ответил {(int)r.StatusCode}");
                    }
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log($"[Skins] Сервер сессий: {ex.Message}");
                }

                if (noSkin) { SetSkinStatus(TrS("nickNoSkin")); return; }

                if (png == null)
                {
                    slim = null;
                    foreach (string mirror in new[] { "https://crafatar.com/skins/", "https://crafatar.euphoriadevelopment.uk/skins/" })
                    {
                        try
                        {
                            byte[] data = await http.GetByteArrayAsync(mirror + id, cts.Token);
                            if (IsValidSkinPng(data)) { png = data; break; }
                        }
                        catch (OperationCanceledException) when (cts.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Log($"[Skins] {mirror}: {ex.Message}");
                        }
                    }
                }

                if (png == null) { SetSkinStatus(TrS("nickRateLimit")); return; }
                if (skinsOverlay == null) return;

                previewPng = png;
                previewName = nick;
                previewSlim = slim ?? false;
                if (selectedSkinCard != null)
                {
                    selectedSkinCard.BorderBrush = new SolidColorBrush(Colors.Transparent);
                    selectedSkinCard = null;
                }
                skinStatus.Text = "";
                ShowOnModel(png, slim == null ? "auto" : slim.Value ? "slim" : "classic");
                UpdateSkinTexts();
            }
            catch (Exception ex)
            {
                Log($"[Skins] Скин по нику {nick}: {ex.Message}");
                SetSkinStatus(TrS("offline"));
            }
            finally
            {
                if (skinsOverlay != null) skinNickBtn.IsEnabled = true;
            }
        }

        private void SetSkinStatus(string text)
        {
            if (skinsOverlay != null) skinStatus.Text = text;
        }

        private static bool IsValidSkinPng(byte[] b)
        {
            if (b.Length < 24 || b.Length > 256 * 1024) return false;
            if (b[0] != 0x89 || b[1] != 0x50 || b[2] != 0x4E || b[3] != 0x47) return false;

            int w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
            int h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
            return (w == 64 || w == 128 || w == 256) && (h == w || h == w / 2);
        }

        private async Task PickSkinFileAsync()
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                picker.FileTypeFilter.Add(".png");

                var file = await picker.PickSingleFileAsync();
                if (file == null || skinsOverlay == null) return;

                byte[] bytes = await File.ReadAllBytesAsync(file.Path);
                if (!IsValidSkinPng(bytes))
                {
                    skinStatus.Text = TrS("badFile");
                    return;
                }

                previewPng = bytes;
                previewName = file.Name;
                skinStatus.Text = "";
                if (selectedSkinCard != null)
                {
                    selectedSkinCard.BorderBrush = new SolidColorBrush(Colors.Transparent);
                    selectedSkinCard = null;
                }
                ShowOnModel(bytes, "auto");
                UpdateSkinTexts();
            }
            catch (Exception ex)
            {
                Log($"[Skins] Выбор файла: {ex.Message}");
            }
        }

        private static async Task<string?> ReadSkinServerErrorAsync(HttpResponseMessage resp)
        {
            string body = await resp.Content.ReadAsStringAsync();
            string detail = body;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String)
                    detail = d.GetString() ?? body;
            }
            catch { }

            return detail switch
            {
                "bad_token" => TrA("sessionExpired"),
                "bad_png" or "bad_size" or "file_too_big" => TrS("badFile"),
                _ => detail
            };
        }

        private async Task ApplyPreviewSkinAsync()
        {
            if (previewPng == null || SkinServer == "" || !LoggedIn || skinsOverlay == null) return;

            skinApplyBtn.IsEnabled = false;
            skinStatus.Text = TrS("applying");

            try
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(accountName), "username");
                form.Add(new StringContent(accountToken), "token");
                form.Add(new StringContent(previewSlim ? "true" : "false"), "slim");

                var file = new ByteArrayContent(previewPng);
                file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(file, "file", "skin.png");

                using var resp = await http.PostAsync($"{SkinServer}/api/upload-skin", form);
                if (!resp.IsSuccessStatusCode)
                {
                    if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) HandleSessionExpired();
                    string error = await ReadSkinServerErrorAsync(resp) ?? resp.StatusCode.ToString();
                    if (skinsOverlay != null) skinStatus.Text = string.Format(TrS("applyFail"), error);
                    return;
                }

                Directory.CreateDirectory(ConfigDir);
                await File.WriteAllBytesAsync(MySkinFile, previewPng);
                await File.WriteAllTextAsync(MySkinMetaFile, previewSlim ? "{\"slim\":true}" : "{\"slim\":false}");
                mySkinPng = previewPng;
                mySkinSlim = previewSlim;
                skinAppliedNick = accountName;
                SaveAccount();

                await EnsureAuthlibInjectorAsync();

                skinSourceVersion = null;
                _ = LoadSkinAsync();

                if (skinsOverlay != null) skinStatus.Text = TrS("applied");
            }
            catch (Exception ex)
            {
                Log($"[Skins] Применение: {ex}");
                if (skinsOverlay != null)
                    skinStatus.Text = string.Format(TrS("applyFail"), IsNetworkError(ex) ? TrS("offline") : ex.Message);
            }
            finally
            {
                if (skinsOverlay != null) UpdateSkinTexts();
            }
        }

        private async Task ResetSkinAsync()
        {
            if (SkinServer == "" || !LoggedIn || skinsOverlay == null) return;

            try
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(accountName), "username");
                form.Add(new StringContent(accountToken), "token");

                using var resp = await http.PostAsync($"{SkinServer}/api/reset-skin", form);
                if (!resp.IsSuccessStatusCode)
                {
                    if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) HandleSessionExpired();
                    string error = await ReadSkinServerErrorAsync(resp) ?? resp.StatusCode.ToString();
                    if (skinsOverlay != null) skinStatus.Text = string.Format(TrS("applyFail"), error);
                    return;
                }

                try { File.Delete(MySkinFile); File.Delete(MySkinMetaFile); } catch { }
                skinAppliedNick = "";
                SaveAccount();

                skinSourceVersion = null;
                _ = LoadSkinAsync();

                if (skinsOverlay != null)
                {
                    previewPng = null;
                    skinStatus.Text = "";
                    await LoadMySkinAsync();
                }
            }
            catch (Exception ex)
            {
                Log($"[Skins] Сброс: {ex.Message}");
                if (skinsOverlay != null)
                    skinStatus.Text = string.Format(TrS("applyFail"), IsNetworkError(ex) ? TrS("offline") : ex.Message);
            }
        }

        private string AuthlibJarPath => System.IO.Path.Combine(ExtrasDir, "authlib-injector.jar");

        private async Task<bool> EnsureAuthlibInjectorAsync()
        {
            if (FileOk(AuthlibJarPath)) return true;

            try
            {
                Directory.CreateDirectory(ExtrasDir);

                using var doc = JsonDocument.Parse(
                    await http.GetStringAsync("https://authlib-injector.yushi.moe/artifact/latest.json"));
                string url = doc.RootElement.GetProperty("download_url").GetString()
                             ?? throw new InvalidDataException("нет download_url");

                string? sha256 = doc.RootElement.TryGetProperty("checksums", out var sums)
                                 && sums.TryGetProperty("sha256", out var s) ? s.GetString() : null;

                await DownloadWithProgressAsync(url, AuthlibJarPath, null, CancellationToken.None);

                if (sha256 != null)
                {
                    string actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(AuthlibJarPath)));
                    if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(AuthlibJarPath);
                        throw new InvalidDataException("контрольная сумма не совпала");
                    }
                }

                Log("[Skins] Скачан authlib-injector");
                return true;
            }
            catch (Exception ex)
            {
                Log($"[Skins] Не удалось скачать authlib-injector: {ex.Message}");
                try { if (File.Exists(AuthlibJarPath)) File.Delete(AuthlibJarPath); } catch { }
                return false;
            }
        }

        private async Task<string?> PrepareSkinLaunchAsync(MSession session)
        {
            try
            {
                if (!IsSkinAppliedForCurrentNick()) return null;

                if (!FileOk(AuthlibJarPath) && !(isOnline && await EnsureAuthlibInjectorAsync()))
                {
                    Log("[Skins] Нет authlib-injector, запускаем без скина");
                    return null;
                }

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var resp = await http.GetAsync($"{SkinServer}/api/yggdrasil", cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    Log($"[Skins] Сервер скинов ответил {(int)resp.StatusCode}, запускаем без скина");
                    return null;
                }

                session.UUID = OfflineUuid(playerName);

                string jar = AuthlibJarPath.Replace('\\', '/');

                if (jar.Contains(' ')) jar = "\"" + jar + "\"";
                Log("[Skins] Подключаем скины через authlib-injector");
                return $"-javaagent:{jar}={SkinServer}/api/yggdrasil";
            }
            catch (Exception ex)
            {
                Log($"[Skins] Запускаем без скина: {ex.Message}");
                return null;
            }
        }

        private void WriteSkinsPage()
        {
            Directory.CreateDirectory(ExtrasDir);
            File.WriteAllText(System.IO.Path.Combine(ExtrasDir, "skins.html"), SkinsHtml);
        }

        private const string SkinsHtml = """
<!DOCTYPE html>
<html>
<head>
<meta charset="utf-8">
<script src="skinview3d.bundle.js"></script>
<style>
  html, body { margin: 0; height: 100%; background: transparent; overflow: hidden; }
  #stage { position: absolute; inset: 0; }
  canvas { display: block; margin: 0 auto; cursor: grab; }
  canvas:active { cursor: grabbing; }
</style>
</head>
<body>
<div id="stage"><canvas id="skin"></canvas></div>
<script>
  var viewer = null;
  var pending = null;

  function post(m) { try { window.chrome.webview.postMessage(m); } catch (e) {} }

  function inferSlim(img) {
    if (img.height < img.width) return false;
    var c = document.createElement('canvas');
    c.width = img.width; c.height = img.height;
    var g = c.getContext('2d', { willReadFrequently: true });
    g.drawImage(img, 0, 0);
    var s = img.width / 64;
    var areas = [[50, 16, 2, 4], [54, 20, 2, 12], [42, 48, 2, 4], [46, 52, 2, 12]];
    for (var i = 0; i < areas.length; i++) {
      var a = areas[i];
      var d = g.getImageData(a[0] * s, a[1] * s, a[2] * s, a[3] * s).data;
      for (var j = 3; j < d.length; j += 4) if (d[j] !== 0) return false;
    }
    return true;
  }

  function applySkin(url, slim) {
    viewer.loadSkin(url, { model: slim ? 'slim' : 'default' });
  }

  window.previewSkin = function (url, hint) {
    var img = new Image();
    img.onload = function () {
      var slim = hint === 'slim' ? true : hint === 'classic' ? false : inferSlim(img);
      if (viewer) applySkin(url, slim); else pending = [url, slim];
      post('slim:' + slim);
    };
    img.onerror = function () { post('error'); };
    img.src = url;
  };

  function resize() {
    if (!viewer) return;
    var w = Math.max(160, window.innerWidth);
    var h = Math.max(200, window.innerHeight);
    viewer.width = w;
    viewer.height = h;
  }

  function init() {
    if (typeof skinview3d === 'undefined') { post('no3d'); return; }
    viewer = new skinview3d.SkinViewer({ canvas: document.getElementById('skin'), width: 300, height: 400 });
    viewer.fov = 20;
    viewer.zoom = 0.75;
    viewer.animation = new skinview3d.IdleAnimation();
    viewer.controls.enableRotate = true;
    viewer.controls.enableZoom = false;
    viewer.controls.enablePan = false;
    resize();
    window.addEventListener('resize', resize);
    if (pending) { applySkin(pending[0], pending[1]); pending = null; }
    post('ready');
  }

  init();
</script>
</body>
</html>
""";
    }
}