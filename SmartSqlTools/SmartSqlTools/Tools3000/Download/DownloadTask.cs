using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SmartSqlTools.Tools3000.Download
{
    /// <summary>
    /// 下载任务模型。属性更新会回到创建时的 UI 线程，便于直接绑定 DataGrid。
    /// </summary>
    public sealed class DownloadTask : INotifyPropertyChanged
    {
        private readonly SynchronizationContext _ui;
        private string _status = "等待中";
        private string _error;
        private long _total;
        private long _received;
        private string _speedText = "-";
        private string _fileName;
        private string _savePath;
        private string _url;

        public DownloadTask()
        {
            _ui = SynchronizationContext.Current;
            Id = Guid.NewGuid().ToString("N");
        }

        public string Id { get; }

        public string Url
        {
            get => _url;
            set => SetField(ref _url, value);
        }

        public string FileName
        {
            get => _fileName;
            set => SetField(ref _fileName, value);
        }

        public string SavePath
        {
            get => _savePath;
            set => SetField(ref _savePath, value);
        }

        public string Status
        {
            get => _status;
            private set => SetField(ref _status, value);
        }

        public string Error
        {
            get => _error;
            private set => SetField(ref _error, value);
        }

        public long Total
        {
            get => _total;
            private set
            {
                if (SetField(ref _total, value))
                {
                    OnPropertyChanged(nameof(Progress));
                    OnPropertyChanged(nameof(ProgressText));
                    OnPropertyChanged(nameof(SizeText));
                }
            }
        }

        public long Received
        {
            get => _received;
            private set
            {
                if (SetField(ref _received, value))
                {
                    OnPropertyChanged(nameof(Progress));
                    OnPropertyChanged(nameof(ProgressText));
                    OnPropertyChanged(nameof(SizeText));
                }
            }
        }

        public string SpeedText
        {
            get => _speedText;
            private set => SetField(ref _speedText, value);
        }

        public double Progress => Total > 0 ? Math.Min(100, Received * 100.0 / Total) : 0;

        public string ProgressText => Total > 0 ? $"{Progress:0.0}%" : "-";

        public string SizeText => Total > 0
            ? $"{FormatSize(Received)} / {FormatSize(Total)}"
            : FormatSize(Received);

        public event PropertyChangedEventHandler PropertyChanged;

        public void Prepare()
        {
            Post(() =>
            {
                Status = "准备中";
                Error = null;
                SpeedText = "-";
            });
        }

        public void BeginRun(long total)
        {
            Post(() =>
            {
                Total = total;
                Received = 0;
                Status = "下载中";
                Error = null;
            });
        }

        public void UpdateProgress(long received, long total, double bytesPerSecond)
        {
            Post(() =>
            {
                if (total > 0)
                {
                    Total = total;
                }
                Received = received;
                SpeedText = bytesPerSecond > 0 ? FormatSize((long)bytesPerSecond) + "/s" : "-";
            });
        }

        public void Complete()
        {
            Post(() =>
            {
                Status = "已完成";
                SpeedText = "-";
                if (Total > 0)
                {
                    Received = Total;
                }
            });
        }

        public void Fail(string message)
        {
            Post(() =>
            {
                Status = "失败";
                Error = message;
                SpeedText = "-";
            });
        }

        public void Cancel()
        {
            Post(() =>
            {
                Status = "已暂停";
                SpeedText = "-";
            });
        }

        public void Restore(string status)
        {
            // 上次退出时未完成的运行态恢复为暂停
            if (string.Equals(status, "下载中", StringComparison.Ordinal) || string.Equals(status, "准备中", StringComparison.Ordinal))
            {
                Status = "已暂停";
            }
            else
            {
                Status = status ?? "已暂停";
            }
        }

        public void SetKnownSize(long total, long received)
        {
            Post(() =>
            {
                if (total > 0)
                {
                    Total = total;
                }
                if (received > 0)
                {
                    Received = received;
                }
            });
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes + " B";
            }
            if (bytes < 1024L * 1024)
            {
                return (bytes / 1024.0).ToString("0.0") + " KB";
            }
            if (bytes < 1024L * 1024 * 1024)
            {
                return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
            }
            return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
        }

        private void Post(Action action)
        {
            if (_ui != null)
            {
                _ui.Post(_ => action(), null);
            }
            else
            {
                action();
            }
        }

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value))
            {
                return false;
            }
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        private void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
