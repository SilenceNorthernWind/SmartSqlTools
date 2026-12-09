using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.WindowsAPICodePack.Dialogs;
using SmartSqlTools.Helper;
using SmartSqlTools.Views;

namespace SmartSqlTools.UserControl
{
    /// <summary>
    /// CSV 文本与表格互转
    /// </summary>
    public partial class UcCsvTool : BaseUserControl
    {
        private sealed class DelimiterItem
        {
            public string Display { get; set; }
            public string Value { get; set; }
        }

        public UcCsvTool()
        {
            InitializeComponent();
            DataContext = this;
            ComDelimiter.ItemsSource = new List<DelimiterItem>
            {
                new DelimiterItem { Display = "逗号 ,", Value = "," },
                new DelimiterItem { Display = "分号 ;", Value = ";" },
                new DelimiterItem { Display = "制表符 \\t", Value = "\t" },
                new DelimiterItem { Display = "竖线 |", Value = "|" }
            };
            ComDelimiter.SelectedIndex = 0;
        }

        private string CurrentDelimiter => (ComDelimiter.SelectedItem as DelimiterItem)?.Value ?? ",";

        /// <summary>
        /// 返回
        /// </summary>
        private void BtnReturn_Click(object sender, RoutedEventArgs e)
        {
            var parentWindow = (ToolBox)Window.GetWindow(this);
            parentWindow.UcBox.Content = new UcMainTools();
        }

        /// <summary>
        /// 表格文本转 CSV
        /// </summary>
        private void BtnToCsv_Click(object sender, RoutedEventArgs e)
        {
            var source = TextCsvEditor.Text;
            if (string.IsNullOrWhiteSpace(source))
            {
                Oops.Oh("请先粘贴表格文本");
                return;
            }

            try
            {
                var rows = source.Replace("\r\n", "\n").Replace('\r', '\n')
                    .Split('\n')
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(SplitTableLine)
                    .ToList();
                if (rows.Count == 0)
                {
                    Oops.Oh("没有解析到有效行");
                    return;
                }

                TextCsvEditor.Text = BuildCsv(rows, CurrentDelimiter);
                RefreshPreview();
                Oops.Success("已转换为CSV格式");
            }
            catch (Exception ex)
            {
                Oops.Oh($"转换失败：{ex.Message}");
            }
        }

        /// <summary>
        /// CSV 转表格文本
        /// </summary>
        private void BtnToTable_Click(object sender, RoutedEventArgs e)
        {
            var source = TextCsvEditor.Text;
            if (string.IsNullOrWhiteSpace(source))
            {
                Oops.Oh("请先粘贴CSV文本");
                return;
            }

            try
            {
                var rows = ReadCsv(source, CurrentDelimiter);
                if (rows.Count == 0)
                {
                    Oops.Oh("没有解析到有效行");
                    return;
                }

                var builder = new StringBuilder();
                foreach (var row in rows)
                {
                    builder.AppendLine(string.Join("\t", row));
                }
                TextCsvEditor.Text = builder.ToString().TrimEnd();
                RefreshPreview();
                Oops.Success("已转换为表格文本");
            }
            catch (Exception ex)
            {
                Oops.Oh($"转换失败：{ex.Message}");
            }
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            TextCsvEditor.Text = string.Empty;
            GridPreview.ItemsSource = null;
            TextPreviewTip.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 导入 CSV 文件到编辑器
        /// </summary>
        private void BtnImportFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonOpenFileDialog
            {
                IsFolderPicker = false,
                Multiselect = false
            };
            dialog.Filters.Add(new CommonFileDialogFilter("CSV 文件", "*.csv"));
            dialog.Filters.Add(new CommonFileDialogFilter("文本文件", "*.txt"));
            if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
            {
                return;
            }

            try
            {
                var encoding = DetectEncoding(dialog.FileName);
                TextCsvEditor.Text = File.ReadAllText(dialog.FileName, encoding);
                RefreshPreview();
                Oops.Success("文件已导入");
            }
            catch (Exception ex)
            {
                Oops.Oh($"读取文件失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 将编辑器内容导出为 CSV 文件
        /// </summary>
        private void BtnExportFile_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TextCsvEditor.Text))
            {
                Oops.Oh("内容为空，无法导出");
                return;
            }

            var dialog = new CommonSaveFileDialog
            {
                DefaultFileName = $"csv_{DateTime.Now:yyyyMMddHHmmss}",
                DefaultExtension = "csv"
            };
            dialog.Filters.Add(new CommonFileDialogFilter("CSV 文件", "*.csv"));
            if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
            {
                return;
            }

            try
            {
                File.WriteAllText(dialog.FileName, TextCsvEditor.Text, new UTF8Encoding(true));
                Oops.Success($"已导出到 {dialog.FileName}");
            }
            catch (Exception ex)
            {
                Oops.Oh($"导出失败：{ex.Message}");
            }
        }

        private void RefreshPreview()
        {
            try
            {
                var rows = ReadCsv(TextCsvEditor.Text, CurrentDelimiter);
                if (rows.Count == 0)
                {
                    GridPreview.ItemsSource = null;
                    TextPreviewTip.Visibility = Visibility.Visible;
                    return;
                }

                var table = new DataTable();
                var headerRow = CheckHasHeader.IsChecked == true && rows.Count > 1;
                var columnCount = rows.Max(x => x.Count);
                for (var i = 0; i < columnCount; i++)
                {
                    var name = headerRow && i < rows[0].Count && !string.IsNullOrWhiteSpace(rows[0][i])
                        ? rows[0][i]
                        : $"列{i + 1}";
                    var unique = name;
                    var suffix = 1;
                    while (table.Columns.Contains(unique))
                    {
                        unique = $"{name}_{suffix++}";
                    }
                    table.Columns.Add(unique, typeof(string));
                }

                foreach (var row in headerRow ? rows.Skip(1) : rows)
                {
                    var values = new object[columnCount];
                    for (var i = 0; i < columnCount; i++)
                    {
                        values[i] = i < row.Count ? row[i] : string.Empty;
                    }
                    table.Rows.Add(values);
                }

                GridPreview.ItemsSource = table.DefaultView;
                TextPreviewTip.Visibility = table.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch
            {
                GridPreview.ItemsSource = null;
                TextPreviewTip.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// 解析一行表格文本，支持制表符、竖线分隔
        /// </summary>
        private static List<string> SplitTableLine(string line)
        {
            var delimiter = line.Contains("\t") ? '\t' : line.Contains("|") ? '|' : '\0';
            if (delimiter == '\0')
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("|"))
                {
                    trimmed = trimmed.Substring(1);
                }
                if (trimmed.EndsWith("|"))
                {
                    trimmed = trimmed.Substring(0, trimmed.Length - 1);
                }
                return new List<string> { trimmed };
            }

            var cells = line.Split(delimiter).Select(x => x.Trim()).ToList();
            if (cells.Count > 0 && cells[0].Length == 0 && delimiter == '|')
            {
                cells.RemoveAt(0);
            }
            if (cells.Count > 0 && cells[cells.Count - 1].Length == 0 && delimiter == '|')
            {
                cells.RemoveAt(cells.Count - 1);
            }
            return cells;
        }

        /// <summary>
        /// 用 CsvHelper 解析 CSV 文本，先按当前分隔符，失败时回退逗号
        /// </summary>
        private static List<List<string>> ReadCsv(string text, string delimiter)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return new List<List<string>>();
            }

            var config = new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                Delimiter = delimiter,
                HasHeaderRecord = false,
                BadDataFound = null,
                MissingFieldFound = null,
                DetectColumnCountChanges = false,
                TrimOptions = TrimOptions.Trim
            };

            using (var reader = new StringReader(text))
            using (var csv = new CsvReader(reader, config))
            {
                var rows = new List<List<string>>();
                while (csv.Read())
                {
                    var record = csv.Context.Parser.Record;
                    if (record == null)
                    {
                        continue;
                    }
                    var cells = record.Select(x => x ?? string.Empty).ToList();
                    if (cells.Any(x => !string.IsNullOrWhiteSpace(x)))
                    {
                        rows.Add(cells);
                    }
                }
                return rows;
            }
        }

        /// <summary>
        /// 用 CsvHelper 生成 CSV 文本
        /// </summary>
        private string BuildCsv(List<List<string>> rows, string delimiter)
        {
            var config = new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                Delimiter = delimiter
            };

            using (var writer = new StringWriter())
            using (var csv = new CsvWriter(writer, config))
            {
                foreach (var row in rows)
                {
                    foreach (var cell in row)
                    {
                        csv.WriteField(cell);
                    }
                    csv.NextRecord();
                }
                return writer.ToString().TrimEnd();
            }
        }

        /// <summary>
        /// 有 BOM 按 BOM，否则按 UTF-8 严格解码，失败则回退 GBK
        /// </summary>
        private static Encoding DetectEncoding(string fileName)
        {
            var bytes = File.ReadAllBytes(fileName);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return new UTF8Encoding(true);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode;
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode;
            }

            try
            {
                new UTF8Encoding(false, true).GetString(bytes);
                return new UTF8Encoding(false);
            }
            catch
            {
                return Encoding.GetEncoding("GBK");
            }
        }
    }
}
