using Microsoft.Web.WebView2.Core;
using System;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZetLauncher
{
    public sealed partial class MainWindow
    {
        private const string WebHost = "zet.profile";
        private const string Skinview3dFile = "skinview3d.bundle.js";
        private const string Skinview3dUrl =
            "https://cdn.jsdelivr.net/npm/skinview3d@3.4.2/bundles/skinview3d.bundle.js";
        private const string FontCssUrl = "https://fonts.googleapis.com/css2?family=Press+Start+2P";

        private string ExtrasDir => System.IO.Path.Combine(ConfigDir, "extras");

        private static bool FileOk(string file) => File.Exists(file) && new FileInfo(file).Length > 0;

        private bool WebInstalled => FileOk(System.IO.Path.Combine(ExtrasDir, Skinview3dFile));

        private string? FindFontFile()
        {
            foreach (string name in new[] { "PressStart2P.ttf", "PressStart2P.woff2" })
            {
                string file = System.IO.Path.Combine(ExtrasDir, name);
                if (FileOk(file)) return file;
            }
            return null;
        }

        private static async Task DownloadWithProgressAsync(
            string url, string target, IProgress<double>? progress, CancellationToken ct)
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long? total = resp.Content.Headers.ContentLength;
            string tmp = target + ".tmp";

            try
            {
                await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                await using (var dst = File.Create(tmp))
                {
                    var buffer = new byte[81920];
                    long read = 0;
                    int n;

                    while ((n = await src.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                    {
                        await dst.WriteAsync(buffer, 0, n, ct);
                        read += n;

                        double ratio = total is > 0
                            ? (double)read / total.Value
                            : Math.Min(0.95, 1 - Math.Exp(-read / 400_000.0));
                        progress?.Report(Math.Clamp(ratio, 0, 1));
                    }
                }

                if (new FileInfo(tmp).Length == 0) throw new InvalidDataException("пустой файл");
                File.Move(tmp, target, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private async Task InstallWebAssetsAsync(IProgress<double> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(ExtrasDir);

            string js = System.IO.Path.Combine(ExtrasDir, Skinview3dFile);
            if (!FileOk(js))
            {
                await DownloadWithProgressAsync(Skinview3dUrl, js,
                    new Progress<double>(r => progress.Report(r * 0.85)), ct);
                Log("[Web] Скачана 3D-библиотека");
            }
            progress.Report(0.85);

            if (FindFontFile() == null)
            {
                try
                {
                    string css = await http.GetStringAsync(FontCssUrl, ct);

                    var m = Regex.Match(css, @"/\*\s*latin\s*\*/[^}]*?url\((?<u>[^)]+)\)", RegexOptions.Singleline);
                    if (!m.Success) m = Regex.Match(css, @"url\((?<u>[^)]+)\)");

                    if (m.Success)
                    {
                        string url = m.Groups["u"].Value.Trim('\'', '"');
                        string ext = url.Contains(".woff2") ? ".woff2" : ".ttf";

                        await DownloadWithProgressAsync(url,
                            System.IO.Path.Combine(ExtrasDir, "PressStart2P" + ext),
                            new Progress<double>(r => progress.Report(0.85 + r * 0.15)), ct);
                        Log("[Web] Скачан пиксельный шрифт");
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log($"[Web] Шрифт не скачался: {ex.Message}");
                }
            }

            progress.Report(1);
        }

        private void WriteProfilePage()
        {
            Directory.CreateDirectory(ExtrasDir);

            string? font = FindFontFile();
            string fontFace = font == null
                ? ""
                : "@font-face { font-family: 'Press Start 2P'; src: url('"
                  + System.IO.Path.GetFileName(font) + "'); }";

            string html = ProfileHtml
                .Replace("/*FONT_FACE*/", fontFace)
                .Replace("/*THEME_CLASS*/", IsLightTheme ? "light" : "");
            File.WriteAllText(System.IO.Path.Combine(ExtrasDir, "profile.html"), html);
        }
    }
}