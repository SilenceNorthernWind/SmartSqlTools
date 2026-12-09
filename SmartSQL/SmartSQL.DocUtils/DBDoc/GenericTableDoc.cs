using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OfficeOpenXml;
using OfficeOpenXml.Style;

namespace SmartSqlTools.DocUtils.DBDoc
{
    /// <summary>
    /// 通用表格导出（复用现有 EPPlus 导出能力），供工具箱的搜索结果 / 剪贴板 / 索引使用。
    /// </summary>
    public static class GenericTableDoc
    {
        /// <summary>
        /// 导出 Excel（.xlsx）
        /// </summary>
        public static void ExportExcel(string filePath, string title, IList<string> headers, IList<string[]> rows)
        {
            if (headers == null || headers.Count == 0)
            {
                throw new ArgumentException("表头不能为空", nameof(headers));
            }
            rows = rows ?? new List<string[]>();

            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Exists)
            {
                fileInfo.Delete();
            }

            using (var package = new ExcelPackage(fileInfo))
            {
                var sheet = package.Workbook.Worksheets.Add("数据");
                var colCount = headers.Count;
                var row = 1;

                // 标题
                sheet.Cells[row, 1, row, colCount].Merge = true;
                sheet.Cells[row, 1].Value = title;
                sheet.Cells[row, 1, row, colCount].Style.Font.Bold = true;
                sheet.Cells[row, 1, row, colCount].Style.Font.Size = 13;
                sheet.Cells[row, 1, row, colCount].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                sheet.Cells[row, 1, row, colCount].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                sheet.Row(row).Height = 24;
                var titleColor = System.Drawing.ColorTranslator.FromHtml("#f2f2f2");
                sheet.Cells[row, 1, row, colCount].Style.Fill.PatternType = ExcelFillStyle.Solid;
                sheet.Cells[row, 1, row, colCount].Style.Fill.BackgroundColor.SetColor(titleColor);
                row++;

                // 表头
                for (var i = 0; i < colCount; i++)
                {
                    sheet.Cells[row, i + 1].Value = headers[i];
                    sheet.Cells[row, i + 1].Style.Font.Bold = true;
                    sheet.Cells[row, i + 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    sheet.Cells[row, i + 1].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                }
                sheet.Row(row).Height = 20;
                row++;

                // 数据
                foreach (var cells in rows)
                {
                    for (var i = 0; i < colCount; i++)
                    {
                        var value = cells != null && i < cells.Length ? cells[i] : string.Empty;
                        sheet.Cells[row, i + 1].Value = value ?? string.Empty;
                        sheet.Cells[row, i + 1].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    }
                    row++;
                }

                // 边框
                if (row > 1)
                {
                    var borderRange = sheet.Cells[1, 1, row - 1, colCount];
                    borderRange.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    borderRange.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                    borderRange.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    borderRange.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    borderRange.Style.WrapText = true;
                    borderRange.Style.ShrinkToFit = true;
                }

                // 列宽：路径/内容/备注/标签宽一些
                for (var i = 0; i < colCount; i++)
                {
                    var header = headers[i] ?? string.Empty;
                    if (header.Contains("路径") || header.Contains("内容") || header.Contains("备注") || header.Contains("地址"))
                    {
                        sheet.Column(i + 1).Width = 46;
                    }
                    else if (header.Contains("标签"))
                    {
                        sheet.Column(i + 1).Width = 20;
                    }
                    else if (header.Contains("时间"))
                    {
                        sheet.Column(i + 1).Width = 20;
                    }
                    else
                    {
                        sheet.Column(i + 1).Width = 14;
                    }
                }

                package.Save();
            }
        }

        /// <summary>
        /// 导出 Markdown（.md）
        /// </summary>
        public static void ExportMarkdown(string filePath, string title, IList<string> headers, IList<string[]> rows)
        {
            if (headers == null || headers.Count == 0)
            {
                throw new ArgumentException("表头不能为空", nameof(headers));
            }
            rows = rows ?? new List<string[]>();

            var sb = new StringBuilder();
            sb.AppendLine($"# {title}");
            sb.AppendLine();
            sb.AppendLine($"导出时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine();
            sb.AppendLine("| " + string.Join(" | ", headers.Select(Escape)) + " |");
            sb.AppendLine("| " + string.Join(" | ", headers.Select(_ => "---")) + " |");
            foreach (var cells in rows)
            {
                var values = new List<string>();
                for (var i = 0; i < headers.Count; i++)
                {
                    values.Add(Escape(cells != null && i < cells.Length ? cells[i] : string.Empty));
                }
                sb.AppendLine("| " + string.Join(" | ", values) + " |");
            }
            sb.AppendLine();
            sb.AppendLine($"共 {rows.Count} 条记录。");

            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(false));
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value.Replace("\\", "\\\\")
                .Replace("|", "\\|")
                .Replace("\r\n", "<br>")
                .Replace("\n", "<br>")
                .Replace("\r", "<br>");
        }
    }
}
