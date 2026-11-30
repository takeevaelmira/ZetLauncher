using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private bool welcomeChecked;
        private bool setupDialogOpen;
        private bool setupSkipped;

        private SolidColorBrush MutedBrush => new(IsLightTheme
            ? Color.FromArgb(255, 82, 82, 91)
            : Color.FromArgb(255, 161, 161, 170));

        private void UpdateProfilePanelUi()
        {
            bool extras = WebInstalled;
            WebMissingPanel.Visibility = extras ? Visibility.Collapsed : Visibility.Visible;
            AccountRequiredPanel.Visibility = extras && !LoggedIn ? Visibility.Visible : Visibility.Collapsed;
            ProfileContent.Visibility = extras && LoggedIn ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void InstallWebAssets_Click(object sender, RoutedEventArgs e) => await InstallWebFlowAsync();

        private async Task ShowWelcomeIfNeededAsync()
        {
            if (welcomeChecked) return;
            welcomeChecked = true;

            if (!WebInstalled && !setupSkipped) await ShowWelcomeDialogAsync();

            await ShowAccountDialogIfNeededAsync();
        }

        private async Task ShowWelcomeDialogAsync()
        {
            string choice = "skip";
            bool allowClose = false;

            var install = MakeButton(Tr("installExtras"), accent: true);
            var skip = MakeButton(Tr("skip"), accent: false);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = Tr("welcomeTitle"),
                Content = new StackPanel
                {
                    Spacing = 12,
                    Width = 380,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = Tr("welcomeText"),
                            TextWrapping = TextWrapping.Wrap,
                            Foreground = MutedBrush
                        },
                        install,
                        skip
                    }
                }
            };

            dialog.Closing += (_, e) => { if (!allowClose) e.Cancel = true; };
            install.Click += (_, _) => { choice = "install"; allowClose = true; dialog.Hide(); };
            skip.Click += (_, _) => { choice = "skip"; allowClose = true; dialog.Hide(); };

            await dialog.ShowAsync();

            if (choice == "install")
            {
                await InstallWebFlowAsync();
            }
            else
            {
                setupSkipped = true;
                SaveSettings();
            }
        }

        private async Task InstallWebFlowAsync()
        {
            if (setupDialogOpen) return;
            setupDialogOpen = true;

            bool installed = false;
            try
            {
                installed = await RunInstallDialogAsync();
                UpdateProfilePanelUi();
            }
            catch (Exception ex)
            {
                Log($"[Setup] Ошибка окна установки: {ex}");
            }
            finally
            {
                setupDialogOpen = false;
            }

            if (!installed) return;

            await ShowAccountDialogIfNeededAsync();
            if (panelOpen) await EnsureProfileAsync();
        }

        private async Task<bool> RunInstallDialogAsync()
        {
            bool success = false;
            bool finished = false;
            bool allowClose = false;
            var cts = new CancellationTokenSource();

            var status = new TextBlock { Text = Tr("downloading"), TextWrapping = TextWrapping.Wrap };
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
            var percent = new TextBlock { Text = "0%", HorizontalAlignment = HorizontalAlignment.Right, Foreground = MutedBrush };
            var retry = MakeButton(Tr("retry"), accent: true);
            retry.Visibility = Visibility.Collapsed;
            var cancel = MakeButton(Tr("cancel"), accent: false);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = DialogTheme,
                Title = Tr("installTitle"),
                Content = new StackPanel
                {
                    Spacing = 12,
                    Width = 380,
                    Children = { status, bar, percent, retry, cancel }
                }
            };

            dialog.Closing += (_, e) => { if (!allowClose) e.Cancel = true; };

            void CloseDialog()
            {
                allowClose = true;
                dialog.Hide();
            }

            async Task RunAttempt()
            {
                finished = false;
                success = false;
                cts = new CancellationTokenSource();

                bar.ShowError = false;
                bar.Value = 0;
                percent.Text = "0%";
                status.Text = Tr("downloading");
                cancel.Content = Tr("cancel");

                try
                {
                    var progress = new Progress<double>(r =>
                    {
                        bar.Value = r * 100;
                        percent.Text = $"{r * 100:0}%";
                    });

                    await InstallWebAssetsAsync(progress, cts.Token);

                    success = true;
                    finished = true;
                    bar.Value = 100;
                    percent.Text = "100%";
                    status.Text = Tr("installed");
                    cancel.Content = Tr("done");
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    CloseDialog();
                }
                catch (Exception ex)
                {
                    Log($"[Setup] Не удалось установить элементы: {ex.Message}");

                    finished = true;
                    bar.ShowError = true;
                    status.Text = IsNetworkError(ex)
                        ? Tr("noInternetRetry")
                        : string.Format(Tr("installFailed"), ex.Message);
                    retry.Visibility = Visibility.Visible;
                    cancel.Content = Tr("close");
                }
            }

            cancel.Click += (_, _) =>
            {
                if (finished) CloseDialog();
                else cts.Cancel();
            };

            retry.Click += async (_, _) =>
            {
                retry.Visibility = Visibility.Collapsed;
                await RunAttempt();
            };

            var show = dialog.ShowAsync();
            _ = RunAttempt();
            await show;

            return success;
        }

        private static Button MakeButton(string text, bool accent)
        {
            var button = new Button
            {
                Content = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(16, 10, 16, 10),
                CornerRadius = new CornerRadius(6),
                FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal
            };

            if (accent)
            {
                var normal = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                var hover = new SolidColorBrush(Color.FromArgb(255, 14, 165, 115));
                var pressed = new SolidColorBrush(Color.FromArgb(255, 12, 143, 100));
                var white = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
                var none = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

                button.Resources["ButtonBackground"] = normal;
                button.Resources["ButtonBackgroundPointerOver"] = hover;
                button.Resources["ButtonBackgroundPressed"] = pressed;
                button.Resources["ButtonForeground"] = white;
                button.Resources["ButtonForegroundPointerOver"] = white;
                button.Resources["ButtonForegroundPressed"] = white;
                button.Resources["ButtonBorderBrush"] = none;
                button.Resources["ButtonBorderBrushPointerOver"] = none;
                button.Resources["ButtonBorderBrushPressed"] = none;
            }

            return button;
        }
    }
}