using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private string accountName = "";
        private string accountToken = "";
        private bool playsAsGuest;
        private bool accountDialogOpen;
        private bool accountPromptShown;

        private bool LoggedIn => accountName != "" && accountToken != "";

        private static string SkinAccountFile => System.IO.Path.Combine(ConfigDir, "skin_account.json");

        private static readonly Dictionary<string, (string Ru, string En)> AccountStrings = new()
        {
            ["accountTitle"] = ("Аккаунт", "Account"),
            ["accountLoggedIn"] = ("Вы вошли как {0}. Ник и скины общие для всех сборок.", "Signed in as {0}. The nickname and skins are shared by all builds."),
            ["accountGuest"] = ("Вы играете без аккаунта (ник {0}): профиль и скины недоступны.", "You play without an account (nickname {0}): profile and skins are unavailable."),
            ["accountNone"] = ("Вы не вошли в аккаунт: профиль и скины недоступны.", "You are not signed in: profile and skins are unavailable."),
            ["signIn"] = ("Войти в аккаунт", "Sign in"),
            ["signOut"] = ("Выйти из аккаунта", "Sign out"),
            ["requiredTitle"] = ("Войдите в аккаунт", "Sign in to continue"),
            ["requiredDesc"] = ("Для работы профиля и скинов нужно войти в аккаунт.", "Sign in to use the profile and skins."),
            ["skinsNeedAccount"] = ("Для работы скинов нужно войти в аккаунт.", "Sign in to use skins."),
            ["modeAccount"] = ("Войти через ZetLauncher", "Sign in with ZetLauncher"),
            ["modeGuest"] = ("Играть без аккаунта", "Play without an account"),
            ["tabLogin"] = ("Вход", "Sign in"),
            ["tabRegister"] = ("Регистрация", "Register"),
            ["nameLabel"] = ("Имя", "Name"),
            ["passwordLabel"] = ("Пароль", "Password"),
            ["guestNickLabel"] = ("Ник", "Nickname"),
            ["guestNote"] = ("Без аккаунта профиль и скины будут недоступны.", "Without an account the profile and skins will be unavailable."),
            ["btnLogin"] = ("Войти", "Sign in"),
            ["btnRegister"] = ("Зарегистрироваться", "Register"),
            ["btnPlay"] = ("Играть", "Play"),
            ["badCredentials"] = ("Неверное имя или пароль", "Wrong name or password"),
            ["nickTaken"] = ("Это имя уже занято", "This name is already taken"),
            ["badUsername"] = ("Имя: от 3 до 16 символов, только латиница, цифры и _", "Name: 3 to 16 characters, Latin letters, digits and _"),
            ["badPassword"] = ("Пароль: от 6 до 64 символов", "Password: 6 to 64 characters"),
            ["tooMany"] = ("Слишком много попыток. Подождите несколько минут.", "Too many attempts. Wait a few minutes."),
            ["offline"] = ("Не удалось связаться с сервером. Проверьте интернет.", "Couldn't reach the server. Check your connection."),
            ["sessionExpired"] = ("Сессия истекла. Войдите в аккаунт заново.", "Your session has expired. Sign in again."),
        };

        private static string TrA(string key) =>
            AccountStrings.TryGetValue(key, out var s) ? (langSetting == "en" ? s.En : s.Ru) : key;

        private void LoadAccount()
        {
            accountName = "";
            accountToken = "";
            skinAppliedNick = "";

            try
            {
                if (!File.Exists(SkinAccountFile)) return;

                using var doc = JsonDocument.Parse(File.ReadAllText(SkinAccountFile));
                var r = doc.RootElement;
                accountName = ReadStr(r, "username");
                accountToken = ReadStr(r, "token");
                skinAppliedNick = ReadStr(r, "appliedNick");

                if (!NickRegex.IsMatch(accountName) || accountToken.Length < 32)
                {
                    accountName = "";
                    accountToken = "";
                    skinAppliedNick = "";
                }
            }
            catch (Exception ex)
            {
                Log($"[Account] Не удалось прочитать аккаунт: {ex.Message}");
            }
        }

        private void SaveAccount()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    w.WriteStartObject();
                    w.WriteString("username", accountName);
                    w.WriteString("token", accountToken);
                    w.WriteString("appliedNick", skinAppliedNick);
                    w.WriteEndObject();
                }
                File.WriteAllBytes(SkinAccountFile, ms.ToArray());
            }
            catch (Exception ex)
            {
                Log($"[Account] Не удалось сохранить аккаунт: {ex.Message}");
            }
        }

        private void InitAccount()
        {
            if (LoggedIn) playerName = accountName;
            ApplyAccountLanguage();
        }

        private void ApplyAccountLanguage()
        {
            AccountRequiredTitleText.Text = TrA("requiredTitle");
            AccountRequiredDescText.Text = TrA("requiredDesc");
            AccountRequiredButton.Content = TrA("signIn");
            AccountLabelText.Text = TrA("accountTitle");
            UpdateAccountUi();
        }

        private void UpdateAccountUi()
        {
            AccountStatusText.Text = LoggedIn
                ? string.Format(TrA("accountLoggedIn"), accountName)
                : playsAsGuest
                    ? string.Format(TrA("accountGuest"), playerName)
                    : TrA("accountNone");
            AccountActionButton.Content = LoggedIn ? TrA("signOut") : TrA("signIn");
            UpdateProfilePanelUi();
        }

        private async void AccountRequired_Click(object sender, RoutedEventArgs e) =>
            await ShowAccountDialogAsync(true, null);

        private async void AccountAction_Click(object sender, RoutedEventArgs e)
        {
            if (LoggedIn) await SignOutAsync();
            else await ShowAccountDialogAsync(true, null);
        }

        private async Task ShowAccountDialogIfNeededAsync()
        {
            if (accountPromptShown || LoggedIn || playsAsGuest || !WebInstalled) return;

            accountPromptShown = true;
            await ShowAccountDialogAsync(true, null);
        }

        private async Task<bool> RequireAccountAsync()
        {
            if (LoggedIn) return true;
            return await ShowAccountDialogAsync(false, TrA("skinsNeedAccount")) && LoggedIn;
        }

        private async Task<bool> ShowAccountDialogAsync(bool allowGuest, string? hint)
        {
            if (accountDialogOpen) return false;
            accountDialogOpen = true;

            try
            {
                bool guestMode = false;
                bool registerMode = false;
                bool completed = false;

                var modeChoice = new RadioButtons { MaxColumns = 2 };
                modeChoice.Items.Add(TrA("modeAccount"));
                modeChoice.Items.Add(TrA("modeGuest"));
                modeChoice.SelectedIndex = 0;

                var tabChoice = new RadioButtons { MaxColumns = 2 };
                tabChoice.Items.Add(TrA("tabLogin"));
                tabChoice.Items.Add(TrA("tabRegister"));
                tabChoice.SelectedIndex = 0;

                var nameBox = new TextBox { MaxLength = 16, PlaceholderText = TrA("nameLabel") };
                var passwordBox = new PasswordBox { MaxLength = 64, PlaceholderText = TrA("passwordLabel") };
                var guestBox = new TextBox { MaxLength = 16, PlaceholderText = TrA("guestNickLabel"), Text = playerName };

                var accountPanel = new StackPanel { Spacing = 8 };
                accountPanel.Children.Add(tabChoice);
                accountPanel.Children.Add(nameBox);
                accountPanel.Children.Add(passwordBox);

                var guestPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
                guestPanel.Children.Add(guestBox);
                guestPanel.Children.Add(new TextBlock
                {
                    Text = TrA("guestNote"),
                    Foreground = MutedBrush,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                });

                var error = new TextBlock { Foreground = RedBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

                var root = new StackPanel { Spacing = 12, Width = 380 };
                if (!string.IsNullOrEmpty(hint))
                    root.Children.Add(new TextBlock { Text = hint, Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap });
                if (allowGuest) root.Children.Add(modeChoice);
                root.Children.Add(accountPanel);
                root.Children.Add(guestPanel);
                root.Children.Add(error);

                var dialog = new ContentDialog
                {
                    XamlRoot = RootGrid.XamlRoot,
                    RequestedTheme = DialogTheme,
                    Title = TrA("accountTitle"),
                    Content = root,
                    PrimaryButtonText = TrA("btnLogin"),
                    CloseButtonText = Tr("close"),
                    DefaultButton = ContentDialogButton.Primary
                };
                dialog.Resources["AccentButtonBackground"] = GreenBrush;
                dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 14, 165, 115));
                dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(255, 12, 143, 100));

                void Refresh()
                {
                    guestMode = allowGuest && modeChoice.SelectedIndex == 1;
                    registerMode = tabChoice.SelectedIndex == 1;
                    accountPanel.Visibility = guestMode ? Visibility.Collapsed : Visibility.Visible;
                    guestPanel.Visibility = guestMode ? Visibility.Visible : Visibility.Collapsed;
                    dialog.PrimaryButtonText = guestMode ? TrA("btnPlay") : registerMode ? TrA("btnRegister") : TrA("btnLogin");
                    error.Visibility = Visibility.Collapsed;
                }

                modeChoice.SelectionChanged += (_, _) => Refresh();
                tabChoice.SelectionChanged += (_, _) => Refresh();

                dialog.PrimaryButtonClick += async (_, args) =>
                {
                    var deferral = args.GetDeferral();
                    dialog.IsPrimaryButtonEnabled = false;

                    try
                    {
                        string? problem = guestMode
                            ? ApplyGuest(guestBox.Text.Trim())
                            : await SubmitAccountAsync(nameBox.Text.Trim(), passwordBox.Password, registerMode);

                        if (problem != null)
                        {
                            error.Text = problem;
                            error.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                        else
                        {
                            completed = true;
                        }
                    }
                    finally
                    {
                        dialog.IsPrimaryButtonEnabled = true;
                        deferral.Complete();
                    }
                };

                await dialog.ShowAsync();

                if (completed) await OnAccountChangedAsync();
                return completed;
            }
            finally
            {
                accountDialogOpen = false;
            }
        }

        private string? ApplyGuest(string nick)
        {
            if (!NickRegex.IsMatch(nick)) return TrA("badUsername");

            accountName = "";
            accountToken = "";
            skinAppliedNick = "";
            playerName = nick;
            playsAsGuest = true;
            SaveSettings();
            SaveAccount();
            return null;
        }

        private async Task<string?> SubmitAccountAsync(string name, string password, bool register)
        {
            if (!NickRegex.IsMatch(name)) return TrA("badUsername");
            if (password.Length < 6 || password.Length > 64) return TrA("badPassword");

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["username"] = name,
                    ["password"] = password
                });

                using var resp = await http.PostAsync($"{SkinServer}/api/{(register ? "register" : "login")}", form, cts.Token);
                string body = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode) return MapAccountError(body, resp.StatusCode);

                using var doc = JsonDocument.Parse(body);
                string user = ReadStr(doc.RootElement, "username");
                string token = ReadStr(doc.RootElement, "token");
                if (!NickRegex.IsMatch(user) || token.Length < 32) return TrA("offline");

                accountName = user;
                accountToken = token;
                playerName = user;
                playsAsGuest = false;
                SaveSettings();
                SaveAccount();
                return null;
            }
            catch (Exception ex)
            {
                Log($"[Account] {(register ? "Регистрация" : "Вход")}: {ex.Message}");
                return IsNetworkError(ex) ? TrA("offline") : ex.Message;
            }
        }

        private static string MapAccountError(string body, HttpStatusCode status)
        {
            string detail = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String)
                    detail = d.GetString() ?? "";
            }
            catch { }

            return detail switch
            {
                "bad_credentials" => TrA("badCredentials"),
                "nick_taken" => TrA("nickTaken"),
                "bad_username" => TrA("badUsername"),
                "bad_password" => TrA("badPassword"),
                "too_many_requests" => TrA("tooMany"),
                "" => status.ToString(),
                _ => detail
            };
        }

        private async Task SignOutAsync()
        {
            string name = accountName;
            string token = accountToken;

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["username"] = name,
                    ["token"] = token
                });
                using var resp = await http.PostAsync($"{SkinServer}/api/logout", form, cts.Token);
            }
            catch (Exception ex)
            {
                Log($"[Account] Выход на сервере не выполнен: {ex.Message}");
            }

            accountName = "";
            accountToken = "";
            skinAppliedNick = "";
            playsAsGuest = true;
            SaveSettings();
            SaveAccount();
            await OnAccountChangedAsync();
        }

        private void HandleSessionExpired()
        {
            accountName = "";
            accountToken = "";
            skinAppliedNick = "";
            playsAsGuest = false;
            SaveSettings();
            SaveAccount();
            _ = OnAccountChangedAsync();
        }

        private async Task SyncSkinFromServerAsync()
        {
            string name = accountName;
            byte[]? png = null;
            bool slim = false;

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                string json = await http.GetStringAsync(
                    $"{SkinServer}/api/yggdrasil/sessionserver/session/minecraft/profile/{OfflineUuid(name)}", cts.Token);

                if (json.Length > 0)
                {
                    using var profile = JsonDocument.Parse(json);
                    foreach (var prop in profile.RootElement.GetProperty("properties").EnumerateArray())
                    {
                        if (prop.GetProperty("name").GetString() != "textures") continue;

                        using var textures = JsonDocument.Parse(Convert.FromBase64String(prop.GetProperty("value").GetString() ?? ""));
                        if (!textures.RootElement.GetProperty("textures").TryGetProperty("SKIN", out var skin)) continue;

                        slim = skin.TryGetProperty("metadata", out var meta)
                               && meta.TryGetProperty("model", out var model)
                               && model.GetString() == "slim";
                        byte[] data = await http.GetByteArrayAsync(skin.GetProperty("url").GetString(), cts.Token);
                        if (IsValidSkinPng(data)) png = data;
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"[Account] Не удалось получить скин с сервера: {ex.Message}");
                return;
            }

            if (!string.Equals(name, accountName, StringComparison.Ordinal)) return;

            try
            {
                if (png != null)
                {
                    Directory.CreateDirectory(ConfigDir);
                    await File.WriteAllBytesAsync(MySkinFile, png);
                    await File.WriteAllTextAsync(MySkinMetaFile, slim ? "{\"slim\":true}" : "{\"slim\":false}");
                    mySkinPng = png;
                    mySkinSlim = slim;
                    skinAppliedNick = name;
                }
                else
                {
                    File.Delete(MySkinFile);
                    File.Delete(MySkinMetaFile);
                    mySkinPng = null;
                    skinAppliedNick = "";
                }
                SaveAccount();
            }
            catch (Exception ex)
            {
                Log($"[Account] Не удалось сохранить скин аккаунта: {ex.Message}");
            }
        }

        private async Task OnAccountChangedAsync()
        {
            if (LoggedIn) await SyncSkinFromServerAsync();

            skinSourceVersion = null;
            UpdateAccountUi();

            if (profilePageReady) await PushProfileStateAsync();
            else if (panelOpen) await EnsureProfileAsync();
        }
    }
}