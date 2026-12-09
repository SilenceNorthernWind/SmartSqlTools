using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using Microsoft.WindowsAPICodePack.Dialogs;
using SmartSqlTools.Helper;
using SmartSqlTools.Views;

namespace SmartSqlTools.UserControl
{
    /// <summary>
    /// ZIP 压缩与解压
    /// </summary>
    public partial class UcZipTool : BaseUserControl
    {
        private sealed class ZipEntryItem
        {
            public string Name { get; set; }
            public string LengthText { get; set; }
            public string CompressedText { get; set; }
        }

        public UcZipTool()
        {
            InitializeComponent();
            DataContext = this;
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
            string[] units = { "B", "KB", "MB", "GB" };
            double size = bytes;
            var index = 0;
            while (size >= 1024 && index < units.Length - 1)
            {
                size /= 1024;
                index++;
            }
            return index == 0 ? $"{bytes} B" : $"{size:0.##} {units[index]}";
        }

        private void BtnPickSource_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonOpenFileDialog { IsFolderPicker = false, Multiselect = false };
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                TextSourcePath.Text = dialog.FileName;
                TextZipPath.Text = Path.ChangeExtension(dialog.FileName, ".zip");
            }
        }

        private void BtnPickFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonOpenFileDialog { IsFolderPicker = true };
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                TextSourcePath.Text = dialog.FileName;
                var parent = Path.GetDirectoryName(dialog.FileName) ?? dialog.FileName;
                TextZipPath.Text = Path.Combine(parent, $"{new DirectoryInfo(dialog.FileName).Name}.zip");
            }
        }

        private void BtnPickZip_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonOpenFileDialog { IsFolderPicker = false, Multiselect = false };
            dialog.Filters.Add(new CommonFileDialogFilter("ZIP 文件", "*.zip"));
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                TextUnzipFile.Text = dialog.FileName;
                TextUnzipFolder.Text = Path.Combine(
                    Path.GetDirectoryName(dialog.FileName) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(dialog.FileName));
                LoadEntries(dialog.FileName);
            }
        }

        private void BtnSaveAs_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonSaveFileDialog
            {
                DefaultFileName = string.IsNullOrWhiteSpace(TextZipPath.Text)
                    ? $"archive_{DateTime.Now:yyyyMMddHHmmss}"
                    : Path.GetFileNameWithoutExtension(TextZipPath.Text),
                DefaultExtension = "zip"
            };
            dialog.Filters.Add(new CommonFileDialogFilter("ZIP 文件", "*.zip"));
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                TextZipPath.Text = dialog.FileName;
            }
        }

        private void BtnCompress_Click(object sender, RoutedEventArgs e)
        {
            var source = (TextSourcePath.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(source))
            {
                Oops.Oh("请先选择待压缩的文件或文件夹");
                return;
            }

            try
            {
                var zipPath = (TextZipPath.Text ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(zipPath))
                {
                    if (Directory.Exists(source))
                    {
                        zipPath = Path.Combine(
                            Path.GetDirectoryName(source.TrimEnd(Path.DirectorySeparatorChar)) ?? source,
                            $"{new DirectoryInfo(source).Name}.zip");
                    }
                    else
                    {
                        zipPath = Path.ChangeExtension(source, ".zip");
                    }
                }

                zipPath = Path.ChangeExtension(zipPath, ".zip");
                if (File.Exists(zipPath))
                {
                    var confirm = HandyControl.Controls.MessageBox.Show(
                        $"文件 {zipPath} 已存在，是否覆盖？", "提示",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question);
                    if (confirm != MessageBoxResult.OK)
                    {
                        return;
                    }
                    File.Delete(zipPath);
                }

                if (Directory.Exists(source))
                {
                    ZipFile.CreateFromDirectory(source, zipPath, CompressionLevel.Optimal, false);
                }
                else if (File.Exists(source))
                {
                    using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                    {
                        archive.CreateEntryFromFile(source, Path.GetFileName(source));
                    }
                }
                else
                {
                    Oops.Oh("路径不存在，请重新选择");
                    return;
                }

                TextZipPath.Text = zipPath;
                TextUnzipFile.Text = zipPath;
                TextUnzipFolder.Text = Path.Combine(
                    Path.GetDirectoryName(zipPath) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(zipPath));
                LoadEntries(zipPath);

                var size = FormatSize(new FileInfo(zipPath).Length);
                Oops.Success($"压缩完成，zip 大小 {size}");
            }
            catch (Exception ex)
            {
                Oops.Oh($"压缩失败：{ex.Message}");
            }
        }

        private void BtnUnzip_Click(object sender, RoutedEventArgs e)
        {
            var zipFile = (TextUnzipFile.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(zipFile))
            {
                Oops.Oh("请先选择待解压的 zip 文件");
                return;
            }
            if (!File.Exists(zipFile))
            {
                Oops.Oh("zip 文件不存在，请重新选择");
                return;
            }

            try
            {
                var target = (TextUnzipFolder.Text ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(target))
                {
                    target = Path.Combine(
                        Path.GetDirectoryName(zipFile) ?? string.Empty,
                        Path.GetFileNameWithoutExtension(zipFile));
                }

                if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                {
                    var confirm = HandyControl.Controls.MessageBox.Show(
                        $"目录 {target} 已存在且非空，继续解压可能覆盖同名文件，是否继续？", "提示",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                    if (confirm != MessageBoxResult.OK)
                    {
                        return;
                    }
                }

                Directory.CreateDirectory(target);
                ZipFile.ExtractToDirectory(zipFile, target);

                TextUnzipFolder.Text = target;
                Oops.Success($"解压完成：{target}");
                Process.Start("explorer.exe", target);
            }
            catch (Exception ex)
            {
                Oops.Oh($"解压失败：{ex.Message}");
            }
        }

        private void BtnInspect_Click(object sender, RoutedEventArgs e)
        {
            var zipFile = (TextUnzipFile.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(zipFile))
            {
                var dialog = new CommonOpenFileDialog { IsFolderPicker = false, Multiselect = false };
                dialog.Filters.Add(new CommonFileDialogFilter("ZIP 文件", "*.zip"));
                if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
                {
                    return;
                }
                zipFile = dialog.FileName;
                TextUnzipFile.Text = zipFile;
            }
            LoadEntries(zipFile);
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            TextSourcePath.Text = string.Empty;
            TextZipPath.Text = string.Empty;
            TextUnzipFile.Text = string.Empty;
            TextUnzipFolder.Text = string.Empty;
            GridEntries.ItemsSource = null;
            TextEntryTip.Visibility = Visibility.Visible;
        }

        private void LoadEntries(string zipFile)
        {
            if (!File.Exists(zipFile))
            {
                Oops.Oh("zip 文件不存在，请重新选择");
                return;
            }

            try
            {
                using (var archive = ZipFile.OpenRead(zipFile))
                {
                    var items = archive.Entries
                        .Select(x => new ZipEntryItem
                        {
                            Name = x.FullName,
                            LengthText = FormatSize(x.Length),
                            CompressedText = FormatSize(x.CompressedLength)
                        })
                        .ToList();

                    GridEntries.ItemsSource = items;
                    TextEntryTip.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    TextEntryTip.Text = items.Count == 0
                        ? "该压缩包内没有条目"
                        : $"共 {items.Count} 个条目";
                    if (items.Count > 0)
                    {
                        TextEntryTip.Visibility = Visibility.Collapsed;
                    }
                }
            }
            catch (Exception ex)
            {
                GridEntries.ItemsSource = null;
                TextEntryTip.Visibility = Visibility.Visible;
                TextEntryTip.Text = "无法读取该压缩包";
                Oops.Oh($"读取失败：{ex.Message}");
            }
        }
    }
}
