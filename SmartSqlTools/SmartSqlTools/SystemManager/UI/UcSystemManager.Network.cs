using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SmartSqlTools.SystemManager;

namespace SmartSqlTools.SystemManager.UI
{
    public partial class UcSystemManager
    {
        private List<HostsEntry> _hosts = new List<HostsEntry>();
        private List<NetworkAdapterInfo> _adapters = new List<NetworkAdapterInfo>();

        private void EnsureNetworkSection()
        {
            switch (TabNetwork.SelectedIndex)
            {
                case 1:
                    EnsureSection("hosts", LoadHostsAsync);
                    break;
                case 3:
                    EnsureSection("adapters", LoadAdaptersAsync);
                    break;
            }
        }

        #region 连通性

        private async void BtnPing_Click(object sender, RoutedEventArgs e)
        {
            var host = (TextNetHost.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(host))
            {
                Info("请输入主机名或 IP 地址。");
                return;
            }
            await RunAsync("正在 Ping " + host + "...", async token =>
            {
                var summary = await NetworkTools.PingAsync(host, 4, token);
                var builder = new StringBuilder();
                builder.AppendLine(summary.SummaryText);
                foreach (var round in summary.Rounds)
                {
                    builder.AppendLine(string.Format("#{0}  {1}  {2}  {3} ms  TTL {4}",
                        round.Sequence, round.Address, round.Status, round.RoundtripMs, round.Ttl));
                }
                Ui(() =>
                {
                    TextNetOutput.Text = builder.ToString();
                    TextNetStatus.Text = summary.Error ?? "Ping 完成。";
                });
            }, text => Ui(() => TextNetStatus.Text = text));
        }

        private async void BtnTrace_Click(object sender, RoutedEventArgs e)
        {
            var host = (TextNetHost.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(host))
            {
                Info("请输入主机名或 IP 地址。");
                return;
            }
            await RunAsync("正在跟踪路由，最多 30 跳...", async token =>
            {
                var hops = await NetworkTools.TracerouteAsync(host, 30, token);
                var builder = new StringBuilder();
                builder.AppendLine("路由跟踪：" + host);
                foreach (var hop in hops)
                {
                    builder.AppendLine(string.Format("{0,3}  {1,-16}  {2}  {3}",
                        hop.Hop, hop.Address, hop.Display, hop.Host));
                }
                Ui(() =>
                {
                    TextNetOutput.Text = builder.ToString();
                    TextNetStatus.Text = hops.Count == 0 ? "没有收到路由响应。" : "路由跟踪完成。";
                });
            }, text => Ui(() => TextNetStatus.Text = text));
        }

        private async void BtnDns_Click(object sender, RoutedEventArgs e)
        {
            var host = (TextNetHost.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(host))
            {
                Info("请输入主机名或 IP 地址。");
                return;
            }
            await RunAsync("正在查询 DNS...", async token =>
            {
                var result = await Task.Run(() => NetworkTools.Lookup(host), token);
                var builder = new StringBuilder();
                builder.AppendLine("DNS 查询：" + host);
                if (!string.IsNullOrEmpty(result.Error))
                {
                    builder.AppendLine(result.Error);
                }
                foreach (var address in result.Addresses)
                {
                    builder.AppendLine("  " + address);
                }
                if (!string.IsNullOrEmpty(result.Reverse))
                {
                    builder.AppendLine("反向解析：" + result.Reverse);
                }
                Ui(() =>
                {
                    TextNetOutput.Text = builder.ToString();
                    TextNetStatus.Text = string.IsNullOrEmpty(result.Error) ? "DNS 查询完成。" : result.Error;
                });
            }, text => Ui(() => TextNetStatus.Text = text));
        }

        #endregion

        #region Hosts

        private async Task LoadHostsAsync()
        {
            await RunAsync("正在读取 hosts...", async token =>
            {
                var list = await Task.Run(() => NetworkTools.ReadHosts(), token);
                _hosts = list;
                Ui(() =>
                {
                    ApplyHostsFilter();
                    TextHostsStatus.Text = "共 " + list.Count + " 条有效记录。hosts 路径："
                        + NetworkTools.HostsPath;
                });
            }, text => Ui(() => TextHostsStatus.Text = text));
        }

        private void ApplyHostsFilter()
        {
            if (GridHosts == null) return;
            var query = (TextHostFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridHosts.ItemsSource = _hosts;
                return;
            }
            GridHosts.ItemsSource = _hosts.Where(x => Contains(x.Address, query)
                || Contains(x.HostName, query) || Contains(x.Comment, query)).ToList();
        }

        private void TextHostFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyHostsFilter();
        }

        private void BtnHostsRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadHostsAsync();
        }

        private async void BtnHostsToggle_Click(object sender, RoutedEventArgs e)
        {
            var items = SelectedItems<HostsEntry>(GridHosts);
            if (items.Count == 0)
            {
                Info("请先选择 hosts 记录。");
                return;
            }
            await RunAsync("正在修改 hosts...", async token =>
            {
                var errors = new List<string>();
                foreach (var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    var enable = !item.Enabled;
                    string error = null;
                    var ok = await Task.Run(() =>
                    {
                        string e;
                        var r = NetworkTools.SetHostsEntryEnabled(item, enable, out e);
                        error = e;
                        return r;
                    }, token);
                    if (!ok) errors.Add(item.HostName + "：" + error);
                }
                await LoadHostsCoreAsync(token);
                Ui(() =>
                {
                    if (errors.Count > 0) Fail(string.Join("\n", errors.Take(6)));
                });
            });
        }

        private async void BtnHostsAdd_Click(object sender, RoutedEventArgs e)
        {
            var address = (TextHostAddress.Text ?? string.Empty).Trim();
            var host = (TextHostName.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(address) || string.IsNullOrEmpty(host))
            {
                Info("请填写 IP 地址和主机名。");
                return;
            }
            await RunAsync("正在添加 hosts 记录...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = NetworkTools.AddHostsEntry(address, host, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("添加失败：" + result.Item2));
                    return;
                }
                Ui(() =>
                {
                    TextHostAddress.Text = string.Empty;
                    TextHostName.Text = string.Empty;
                });
                await LoadHostsCoreAsync(token);
            });
        }

        private async void BtnHostsDelete_Click(object sender, RoutedEventArgs e)
        {
            var items = SelectedItems<HostsEntry>(GridHosts);
            if (items.Count == 0)
            {
                Info("请先选择 hosts 记录。");
                return;
            }
            if (!Confirm("将从 hosts 删除 " + items.Count + " 条记录。\n"
                + "删除前会自动备份 hosts。是否继续？"))
            {
                return;
            }
            await RunAsync("正在删除 hosts 记录...", async token =>
            {
                var errors = new List<string>();
                foreach (var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    string error;
                    if (!NetworkTools.RemoveHostsEntry(item, out error))
                    {
                        errors.Add(item.HostName + "：" + error);
                    }
                }
                await LoadHostsCoreAsync(token);
                Ui(() =>
                {
                    if (errors.Count > 0) Fail(string.Join("\n", errors.Take(6)));
                });
            });
        }

        private async Task LoadHostsCoreAsync(CancellationToken token)
        {
            var list = await Task.Run(() => NetworkTools.ReadHosts(), token);
            _hosts = list;
            Ui(() =>
            {
                ApplyHostsFilter();
                TextHostsStatus.Text = "共 " + list.Count + " 条有效记录。";
            });
        }

        private void BtnHostsOpen_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + NetworkTools.HostsPath + "\"",
                    UseShellExecute = true
                });
                TextHostsStatus.Text = "已用记事本打开 hosts。保存需要管理员权限。";
            }
            catch (Exception ex)
            {
                Fail("无法打开 hosts：" + ex.Message);
            }
        }

        #endregion

        #region 测速

        private async void BtnSpeedTest_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync("正在测速...", async token =>
            {
                Ui(() =>
                {
                    TextSpeedDown.Text = "--";
                    TextSpeedUp.Text = "--";
                    TextSpeedLatency.Text = "--";
                });
                var result = await NetworkTools.TestSpeedAsync(token, message =>
                {
                    Ui(() => TextSpeedStatus.Text = message);
                });
                Ui(() =>
                {
                    if (!string.IsNullOrEmpty(result.Error))
                    {
                        TextSpeedStatus.Text = result.Error;
                        return;
                    }
                    TextSpeedDown.Text = result.DownloadMbps.ToString("0.0");
                    TextSpeedUp.Text = result.UploadMbps.ToString("0.0");
                    TextSpeedLatency.Text = result.LatencyMs.ToString();
                    TextSpeedStatus.Text = "测速完成：" + result.TestedAt.ToString("yyyy-MM-dd HH:mm:ss")
                        + " · 节点 " + result.Server;
                });
            }, text => Ui(() => TextSpeedStatus.Text = text));
        }

        #endregion

        #region 适配器与修复

        private async Task LoadAdaptersAsync()
        {
            await RunAsync("正在读取网络适配器...", async token =>
            {
                var list = await Task.Run(() => NetworkTools.GetAdapters(), token);
                _adapters = list;
                Ui(() =>
                {
                    GridAdapters.ItemsSource = list;
                    TextAdapterStatus.Text = "共 " + list.Count + " 个适配器。";
                });
            }, text => Ui(() => TextAdapterStatus.Text = text));
        }

        private void BtnAdapterRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadAdaptersAsync();
        }

        private async void BtnFlushDns_Click(object sender, RoutedEventArgs e)
        {
            await RunRepairAsync("刷新 DNS 缓存", token => NetworkTools.FlushDns(token));
        }

        private async void BtnResetWinsock_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("重置 Winsock 会恢复网络组件到默认状态，并可能需要重启。\n"
                + "需要管理员权限。是否继续？"))
            {
                return;
            }
            await RunRepairAsync("重置 Winsock", token => NetworkTools.ResetWinsock(token));
        }

        private async void BtnResetTcp_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("重置 TCP/IP 会重写网络协议栈配置，并可能需要重启。\n"
                + "需要管理员权限。是否继续？"))
            {
                return;
            }
            await RunRepairAsync("重置 TCP/IP", token => NetworkTools.ResetTcpIp(token));
        }

        private async Task RunRepairAsync(string name, Func<CancellationToken, NetworkRepairResult> action)
        {
            await RunAsync("正在" + name + "...", async token =>
            {
                var result = await Task.Run(() => action(token), token);
                Ui(() =>
                {
                    TextAdapterStatus.Text = result.Action + (result.Success ? " 完成。" : " 失败：")
                        + (result.Success ? "" : result.Output)
                        + (result.NeedsReboot ? " 需要重启才能生效。" : "");
                    if (!result.Success || result.NeedsReboot)
                    {
                        Info(result.Output + (result.NeedsReboot ? "\n\n需要重启才能生效。" : ""));
                    }
                });
            }, text => Ui(() => TextAdapterStatus.Text = text));
        }

        private void BtnNetworkSettings_Click(object sender, RoutedEventArgs e)
        {
            string error;
            if (!RepairTools.OpenSettingsPage("network-status", out error))
            {
                Fail("无法打开网络设置：" + error);
            }
        }

        #endregion
    }
}
