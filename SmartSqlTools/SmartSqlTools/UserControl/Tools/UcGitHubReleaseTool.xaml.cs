using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Downloader;
using Flurl.Http;
using Microsoft.WindowsAPICodePack.Dialogs;
using Octokit;
using Polly;
using SmartSqlTools.Helper;
using SmartSqlTools.Views;

namespace SmartSqlTools.UserControl
{
    /// <summary>
    /// GitHub Releases 资产浏览与多线程下载（Octokit + Downloader + Flurl/Polly）
    /// </summary>
    public partial class UcGitHubReleaseTool : BaseUserControl
    {
        private sealed class ReleaseItem
        {
            public string TagName { get; set; }
            public string Name { get; set; }
            public string PublishedText { get; set; }
            public string Display { get; set; }
            public IReadOnlyList<ReleaseAsset> Assets { get; set; }
        }

        public sealed class AssetItem
        {
            public string Name { get; set; }
            public long Size { get; set; }
            public string ContentType { get; set; }
            public string Url { get; set; }
            public string SizeText => FormatSize(Size);
        }

        private sealed class MirrorItem
        {
            public string Name { get; set; }
            public string Url { get; set; }
            public bool Direct { get; set; }
        }

        private DownloadService _downloader;
        private bool _downloading;
        private bool _cancelRequested;
        private string _preferredUrl;
        private bool _preferredIsDirect;
        private string _currentAssetUrl;

        public UcGitHubReleaseTool()
        {
            InitializeComponent();
            DataContext = this;
            TextSaveFolder.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        /// <summary>
        /// 返回
        /// </summary>
        private void BtnReturn_Click(object sender, RoutedEventArgs e)
        {
            var parentWindow = (ToolBox)Window.GetWindow(this);
            parentWindow.UcBox.Content = new UcMainTools();
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0)
            {
                return "-";
            }
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes;
            var index = 0;
            while (size >= 1024 && index < units.Length - 1)
            {
                size /= 1024;
                index++;
            }
            return index == 0 ? $"{bytes} B" : $"{size:0.##} {units[index]}";
        }

        /// <summary>
        /// 支持 owner/repo 或 https://github.com/owner/repo
        /// </summary>
        private static bool TryParseRepo(string input, out string owner, out string repo)
        {
            owner = null;
            repo = null;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            var text = input.Trim();
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                uri.Host.IndexOf("github.com", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var segments = uri.AbsolutePath.Trim('/').Split('/');
                if (segments.Length >= 2)
                {
                    owner = segments[0];
                    repo = segments[1];
                }
            }
            else
            {
                var segments = text.Trim('/').Split('/');
                if (segments.Length == 2)
                {
                    owner = segments[0];
                    repo = segments[1];
                }
            }

            if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            {
                return false;
            }

            repo = repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)
                ? repo.Substring(0, repo.Length - 4)
                : repo;
            return true;
        }

        private GitHubClient CreateClient()
        {
            var client = new GitHubClient(new ProductHeaderValue("SmartSQL-ReleaseTool"));
            var token = (TextToken.Text ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(token))
            {
                client.Credentials = new Credentials(token);
            }
            return client;
        }

        private async void BtnFetch_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParseRepo(TextRepo.Text, out var owner, out var repo))
            {
                Oops.Oh("请按 owner/repo 格式填写仓库，例如 ziyuanhuishequ/release-downloader");
                return;
            }

            SetBusy(true, "正在获取 Releases...");
            try
            {
                var client = CreateClient();
                var releases = await client.Repository.Release.GetAll(owner, repo,
                    new ApiOptions { PageSize = 50, PageCount = 1 });

                var items = releases.Select(x => new ReleaseItem
                {
                    TagName = x.TagName,
                    Name = x.Name,
                    PublishedText = x.PublishedAt?.LocalDateTime.ToString("yyyy-MM-dd") ?? "未发布",
                    Display = $"{x.TagName}{(string.IsNullOrWhiteSpace(x.Name) ? string.Empty : "  " + x.Name)}" +
                              (x.Prerelease ? "  (预发布)" : string.Empty) +
                              (x.Draft ? "  [草稿]" : string.Empty),
                    Assets = x.Assets ?? new List<ReleaseAsset>()
                }).ToList();

                CmbRelease.ItemsSource = null;
                CmbRelease.ItemsSource = items;
                GridAssets.ItemsSource = null;
                TextAssetTip.Visibility = Visibility.Visible;
                TextAssetTip.Text = items.Count == 0 ? "该仓库没有发布版本" : "选择版本后可查看发布资产";

                if (items.Count > 0)
                {
                    CmbRelease.SelectedIndex = 0;
                    Oops.Success($"已获取 {items.Count} 个版本");
                }
                else
                {
                    TextReleaseInfo.Text = "没有可用版本";
                    Oops.Oh("该仓库没有发布版本");
                }
            }
            catch (NotFoundException)
            {
                Oops.Oh("仓库不存在，或需要 Token 才能访问私有仓库");
            }
            catch (RateLimitExceededException)
            {
                Oops.Oh("GitHub 接口频率受限，请填写 Token 后重试");
            }
            catch (AuthorizationException)
            {
                Oops.Oh("Token 无效或权限不足");
            }
            catch (Exception ex)
            {
                Oops.Oh($"获取版本失败：{ex.Message}");
            }
            finally
            {
                SetBusy(false, "就绪");
            }
        }

        private void CmbRelease_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            var release = CmbRelease.SelectedItem as ReleaseItem;
            if (release == null)
            {
                GridAssets.ItemsSource = null;
                return;
            }

            var assets = (release.Assets ?? new List<ReleaseAsset>())
                .Select(x => new AssetItem
                {
                    Name = x.Name,
                    Size = x.Size,
                    ContentType = x.ContentType,
                    Url = x.BrowserDownloadUrl
                }).ToList();

            GridAssets.ItemsSource = assets;
            TextReleaseInfo.Text = $"{assets.Count} 个资产 · 发布于 {release.PublishedText}";
            TextAssetTip.Visibility = assets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TextAssetTip.Text = assets.Count == 0 ? "该版本没有发布资产" : string.Empty;

            _preferredUrl = null;
            _preferredIsDirect = false;
            _currentAssetUrl = null;
            TextSpeedResult.Text = "选择资产后可测试各下载线路延迟，并自动使用最快线路";
        }

        private void BtnPickFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonOpenFileDialog { IsFolderPicker = true };
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                TextSaveFolder.Text = dialog.FileName;
            }
        }

        private async void BtnDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_downloading)
            {
                return;
            }
            if (!(GridAssets.SelectedItem is AssetItem asset))
            {
                Oops.Oh("请先选择要下载的资产");
                return;
            }

            var folder = (TextSaveFolder.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(folder))
            {
                Oops.Oh("请先选择保存目录");
                return;
            }

            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex)
            {
                Oops.Oh($"无法创建目录：{ex.Message}");
                return;
            }

            var fileName = SanitizeFileName(asset.Name);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                fileName = $"asset_{DateTime.Now:yyyyMMddHHmmss}";
            }
            var savePath = Path.Combine(folder, fileName);

            if (File.Exists(savePath))
            {
                var confirm = HandyControl.Controls.MessageBox.Show(
                    $"文件 {savePath} 已存在，是否覆盖？", "提示",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.OK)
                {
                    return;
                }
                try
                {
                    File.Delete(savePath);
                }
                catch (Exception ex)
                {
                    Oops.Oh($"无法覆盖已有文件：{ex.Message}");
                    return;
                }
            }

            var usePreferred = !string.IsNullOrWhiteSpace(_preferredUrl) &&
                               string.Equals(asset.Url, _currentAssetUrl, StringComparison.Ordinal);
            var url = usePreferred ? _preferredUrl : asset.Url;
            var isDirect = !usePreferred || _preferredIsDirect;

            var options = new DownloadConfiguration
            {
                ChunkCount = 8,
                ParallelDownload = true,
                MaxTryAgainOnFailover = 3,
                Timeout = 20000,
                RequestConfiguration = new RequestConfiguration
                {
                    UserAgent = "SmartSQL-ReleaseTool",
                    AllowAutoRedirect = true
                }
            };
            var token = (TextToken.Text ?? string.Empty).Trim();
            if (isDirect && !string.IsNullOrWhiteSpace(token))
            {
                options.RequestConfiguration.Headers.Add("Authorization", $"Bearer {token}");
            }

            _cancelRequested = false;
            _downloader = new DownloadService(options);
            _downloader.DownloadStarted += (s, args) => Dispatcher.BeginInvoke(new Action(() =>
            {
                BarDownload.Value = 0;
                TextStatus.Text = $"开始下载 {args.FileName}（{FormatSize(args.TotalBytesToReceive)}）";
            }));
            _downloader.DownloadProgressChanged += (s, args) => Dispatcher.BeginInvoke(new Action(() =>
            {
                BarDownload.Value = Math.Max(0, Math.Min(100, args.ProgressPercentage));
                TextStatus.Text =
                    $"{args.ProgressPercentage:0.0}%  {FormatSize(args.ReceivedBytesSize)}/{FormatSize(args.TotalBytesToReceive)}  " +
                    $"{FormatSize((long)args.BytesPerSecondSpeed)}/s";
            }));

            SetDownloadBusy(true);
            BarDownload.Value = 0;
            TextStatus.Text = "正在连接...";

            try
            {
                await _downloader.DownloadFileTaskAsync(url, savePath, CancellationToken.None);
                if (_cancelRequested)
                {
                    TextStatus.Text = "已取消";
                    Oops.Oh("下载已取消");
                }
                else
                {
                    BarDownload.Value = 100;
                    TextStatus.Text = "下载完成";
                    Oops.Success($"下载完成：{savePath}");
                }
            }
            catch (OperationCanceledException)
            {
                TextStatus.Text = "已取消";
                Oops.Oh("下载已取消");
            }
            catch (Exception ex)
            {
                TextStatus.Text = "下载失败";
                Oops.Oh(_cancelRequested ? "下载已取消" : $"下载失败：{ex.Message}");
            }
            finally
            {
                _downloader?.Dispose();
                _downloader = null;
                _cancelRequested = false;
                SetDownloadBusy(false);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_downloader == null)
            {
                return;
            }
            _cancelRequested = true;
            try
            {
                _downloader.CancelAsync();
                TextStatus.Text = "正在取消...";
            }
            catch
            {
                // 取消异常忽略，最终状态由下载任务回调决定
            }
        }

        private async void BtnSpeedTest_Click(object sender, RoutedEventArgs e)
        {
            if (_downloading)
            {
                return;
            }
            if (!(GridAssets.SelectedItem is AssetItem asset))
            {
                Oops.Oh("请先选择要测速的资产");
                return;
            }

            _currentAssetUrl = asset.Url;
            var mirrors = BuildMirrors(asset.Url);
            BtnSpeedTest.IsEnabled = false;
            TextSpeedResult.Text = "正在测试各下载线路...";

            var results = new List<string>();
            MirrorItem best = null;
            var bestLatency = long.MaxValue;

            foreach (var mirror in mirrors)
            {
                var policy = Policy.Handle<Exception>()
                    .WaitAndRetryAsync(1, _ => TimeSpan.FromMilliseconds(300));
                var watch = new Stopwatch();
                var ok = false;
                long latency = -1;

                try
                {
                    await policy.ExecuteAsync(async () =>
                    {
                        watch.Restart();
                        var response = await mirror.Url
                            .WithTimeout(TimeSpan.FromSeconds(8))
                            .AllowAnyHttpStatus()
                            .WithHeader("User-Agent", "SmartSQL-ReleaseTool")
                            .HeadAsync(CancellationToken.None, HttpCompletionOption.ResponseHeadersRead);
                        watch.Stop();
                        latency = watch.ElapsedMilliseconds;
                        ok = response.StatusCode < 500;
                    });
                }
                catch
                {
                    watch.Stop();
                    ok = false;
                }

                if (ok)
                {
                    results.Add($"{mirror.Name} {latency}ms");
                    if (latency < bestLatency)
                    {
                        bestLatency = latency;
                        best = mirror;
                    }
                }
                else
                {
                    results.Add($"{mirror.Name} 失败");
                }
            }

            BtnSpeedTest.IsEnabled = true;

            if (best != null)
            {
                _preferredUrl = best.Url;
                _preferredIsDirect = best.Direct;
                results.Add($"已选用「{best.Name}」");
                TextSpeedResult.Text = string.Join("  |  ", results);
                Oops.Success($"最快线路：{best.Name}（{bestLatency}ms）");
            }
            else
            {
                _preferredUrl = null;
                _preferredIsDirect = false;
                TextSpeedResult.Text = string.Join("  |  ", results) + "  |  将使用直连地址";
                Oops.Oh("所有下载线路均不可用，将使用直连地址");
            }
        }

        /// <summary>
        /// 常见 GitHub 加速镜像，按顺序测速
        /// </summary>
        private static List<MirrorItem> BuildMirrors(string url)
        {
            return new List<MirrorItem>
            {
                new MirrorItem { Name = "直连", Url = url, Direct = true },
                new MirrorItem { Name = "ghproxy.net", Url = "https://ghproxy.net/" + url },
                new MirrorItem { Name = "gh-proxy.com", Url = "https://gh-proxy.com/" + url },
                new MirrorItem { Name = "ghfast.top", Url = "https://ghfast.top/" + url },
                new MirrorItem { Name = "mirror.ghproxy.com", Url = "https://mirror.ghproxy.com/" + url }
            };
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }
            var fileName = Path.GetFileName(name.Trim());
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(fileName.Where(x => !invalid.Contains(x)).ToArray());
            return cleaned.Trim();
        }

        private void SetBusy(bool busy, string status)
        {
            BtnFetch.IsEnabled = !busy && !_downloading;
            TextRepo.IsEnabled = !busy && !_downloading;
            TextToken.IsEnabled = !busy && !_downloading;
            BtnSpeedTest.IsEnabled = !busy && !_downloading;
            if (status != null)
            {
                TextStatus.Text = status;
            }
        }

        private void SetDownloadBusy(bool busy)
        {
            _downloading = busy;
            BtnDownload.IsEnabled = !busy;
            BtnCancel.IsEnabled = busy;
            BtnFetch.IsEnabled = !busy;
            BtnSpeedTest.IsEnabled = !busy;
            GridAssets.IsEnabled = !busy;
            CmbRelease.IsEnabled = !busy;
            TextRepo.IsEnabled = !busy;
            TextToken.IsEnabled = !busy;
        }
    }
}
