using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 被控端音频回传：WASAPI 环回采集（捕获系统正在播放的声音），统一转成 16 位 PCM。
    /// 数据负载：[声道 int][采样率 int][PCM16 ...]
    /// </summary>
    internal sealed class RemoteAudioCapture : IDisposable
    {
        private const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        private const int AUDCLNT_BUFFERFLAGS_SILENT = 0x00000002;
        private const int CLSCTX_ALL = 0x17;
        private const int E_RENDER = 0;
        private const int E_CONSOLE = 0;
        private const long BufferDuration = 10000000; // 1s（共享模式由系统决定实际大小）

        private Thread _thread;
        private volatile bool _stop;

        public event EventHandler<byte[]> DataAvailable;
        public event EventHandler<string> Failed;

        public bool IsRunning => _thread != null;

        public void Start()
        {
            if (_thread != null)
            {
                return;
            }
            _stop = false;
            _thread = new Thread(CaptureThread)
            {
                IsBackground = true,
                Name = "SmartSqlToolsRemoteAudio"
            };
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true;
            var thread = _thread;
            _thread = null;
            if (thread != null)
            {
                try
                {
                    thread.Join(1500);
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private void CaptureThread()
        {
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            var initialized = false;
            try
            {
                CoInitializeEx(IntPtr.Zero, 0);
                initialized = true;

                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                IMMDevice device;
                if (enumerator.GetDefaultAudioEndpoint(E_RENDER, E_CONSOLE, out device) != 0 || device == null)
                {
                    RaiseFailed("未找到默认播放设备");
                    return;
                }

                var clientId = typeof(IAudioClient).GUID;
                object obj;
                if (device.Activate(ref clientId, CLSCTX_ALL, IntPtr.Zero, out obj) != 0 || obj == null)
                {
                    RaiseFailed("无法激活音频客户端");
                    return;
                }
                client = (IAudioClient)obj;

                IntPtr formatPtr;
                if (client.GetMixFormat(out formatPtr) != 0 || formatPtr == IntPtr.Zero)
                {
                    RaiseFailed("无法获取混音格式");
                    return;
                }

                WAVEFORMATEX format;
                format = (WAVEFORMATEX)Marshal.PtrToStructure(formatPtr, typeof(WAVEFORMATEX));
                try
                {
                    if (client.Initialize(0, AUDCLNT_STREAMFLAGS_LOOPBACK, BufferDuration, 0, formatPtr, IntPtr.Zero) != 0)
                    {
                        RaiseFailed("环回采集初始化失败");
                        return;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(formatPtr);
                }

                var captureId = typeof(IAudioCaptureClient).GUID;
                object service;
                if (client.GetService(ref captureId, out service) != 0 || service == null)
                {
                    RaiseFailed("无法获取采集接口");
                    return;
                }
                capture = (IAudioCaptureClient)service;

                if (client.Start() != 0)
                {
                    RaiseFailed("音频采集启动失败");
                    return;
                }

                var channels = Math.Max(1, (int)format.nChannels);
                var sampleRate = (int)format.nSamplesPerSec;
                var bits = (int)format.wBitsPerSample;
                var tag = format.wFormatTag;

                var pending = new MemoryStream();
                var lastFlush = Environment.TickCount;

                while (!_stop)
                {
                    uint packet;
                    var hr = capture.GetNextPacketSize(out packet);
                    if (hr != 0)
                    {
                        break;
                    }
                    while (packet > 0 && !_stop)
                    {
                        IntPtr data;
                        uint frames;
                        uint flags;
                        ulong devicePosition;
                        ulong qpcPosition;
                        if (capture.GetBuffer(out data, out frames, out flags, out devicePosition, out qpcPosition) != 0)
                        {
                            packet = 0;
                            break;
                        }
                        if (frames > 0)
                        {
                            var pcm = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0
                                ? new byte[frames * channels * 2]
                                : ConvertToPcm16(data, (int)frames, channels, bits, tag);
                            pending.Write(pcm, 0, pcm.Length);
                        }
                        capture.ReleaseBuffer(frames);
                        if (capture.GetNextPacketSize(out packet) != 0)
                        {
                            packet = 0;
                        }
                    }

                    var now = Environment.TickCount;
                    if (pending.Length >= 4096 || (pending.Length > 0 && unchecked(now - lastFlush) >= 120))
                    {
                        lastFlush = now;
                        var body = pending.ToArray();
                        pending.SetLength(0);
                        if (body.Length > 0)
                        {
                            var payload = new byte[8 + body.Length];
                            RemoteTransfer.WriteInt(payload, 0, channels);
                            RemoteTransfer.WriteInt(payload, 4, sampleRate);
                            Buffer.BlockCopy(body, 0, payload, 8, body.Length);
                            DataAvailable?.Invoke(this, payload);
                        }
                    }

                    Thread.Sleep(10);
                }

                try
                {
                    client.Stop();
                }
                catch
                {
                }
            }
            catch (Exception ex)
            {
                RaiseFailed("音频采集异常：" + ex.Message);
            }
            finally
            {
                if (capture != null)
                {
                    try
                    {
                        Marshal.ReleaseComObject(capture);
                    }
                    catch
                    {
                    }
                }
                if (client != null)
                {
                    try
                    {
                        Marshal.ReleaseComObject(client);
                    }
                    catch
                    {
                    }
                }
                if (initialized)
                {
                    try
                    {
                        CoUninitialize();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static byte[] ConvertToPcm16(IntPtr data, int frames, int channels, int bits, ushort tag)
        {
            var samples = frames * channels;
            var output = new byte[samples * 2];
            try
            {
                var isFloat = tag == 3 || (tag == 0xFFFE && bits == 32);
                if (isFloat)
                {
                    var values = new float[samples];
                    Marshal.Copy(data, values, 0, samples);
                    for (var i = 0; i < samples; i++)
                    {
                        var v = (int)Math.Round(values[i] * 32767.0);
                        if (v > 32767)
                        {
                            v = 32767;
                        }
                        else if (v < -32768)
                        {
                            v = -32768;
                        }
                        output[i * 2] = (byte)(v & 0xFF);
                        output[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                    }
                }
                else if (bits == 16)
                {
                    Marshal.Copy(data, output, 0, output.Length);
                }
                else if (bits == 32)
                {
                    var values = new int[samples];
                    Marshal.Copy(data, values, 0, samples);
                    for (var i = 0; i < samples; i++)
                    {
                        var v = values[i] >> 16;
                        output[i * 2] = (byte)(v & 0xFF);
                        output[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                    }
                }
                else if (bits == 24)
                {
                    var raw = new byte[samples * 3];
                    Marshal.Copy(data, raw, 0, raw.Length);
                    for (var i = 0; i < samples; i++)
                    {
                        output[i * 2] = raw[i * 3 + 1];
                        output[i * 2 + 1] = raw[i * 3 + 2];
                    }
                }
                else if (bits == 8)
                {
                    var raw = new byte[samples];
                    Marshal.Copy(data, raw, 0, samples);
                    for (var i = 0; i < samples; i++)
                    {
                        var v = (raw[i] - 128) << 8;
                        output[i * 2] = (byte)(v & 0xFF);
                        output[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                    }
                }
            }
            catch
            {
            }
            return output;
        }

        private void RaiseFailed(string message)
        {
            Failed?.Invoke(this, message);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject
        {
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            int RegisterEndpointNotificationCallback(IntPtr client);
            int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            int OpenPropertyStore(int stgmAccess, out IntPtr properties);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            int GetState(out int state);
        }

        [ComImport]
        [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity,
                IntPtr pFormat, IntPtr audioSessionGuid);
            int GetBufferSize(out uint bufferFrameCount);
            int GetStreamLatency(out long latency);
            int GetCurrentPadding(out uint padding);
            int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr closestMatch);
            int GetMixFormat(out IntPtr deviceFormat);
            int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            int Start();
            int Stop();
            int Reset();
            int SetEventHandle(IntPtr eventHandle);
            int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport]
        [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            int GetBuffer(out IntPtr pData, out uint numFramesToRead, out uint dwFlags,
                out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            int ReleaseBuffer(uint numFramesRead);
            int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();
    }

    /// <summary>
    /// 控制端音频播放：waveOut 播放 16 位 PCM（[声道 int][采样率 int][PCM16 ...]）。
    /// </summary>
    internal sealed class RemoteAudioPlayer : IDisposable
    {
        private const uint WAVE_MAPPER = unchecked((uint)-1);
        private const uint WHDR_DONE = 0x00000001;

        private readonly object _sync = new object();
        private readonly List<PendingBuffer> _pending = new List<PendingBuffer>();
        private IntPtr _handle;
        private int _channels;
        private int _sampleRate;
        private bool _broken;

        public bool IsBroken => _broken;

        public void Play(byte[] payload)
        {
            if (payload == null || payload.Length <= 8 || _broken)
            {
                return;
            }
            var channels = RemoteTransfer.ReadInt(payload, 0);
            var sampleRate = RemoteTransfer.ReadInt(payload, 4);
            if (channels <= 0 || channels > 8 || sampleRate < 8000 || sampleRate > 192000)
            {
                return;
            }
            lock (_sync)
            {
                try
                {
                    if (_handle == IntPtr.Zero || channels != _channels || sampleRate != _sampleRate)
                    {
                        Open(channels, sampleRate);
                    }
                    Reclaim();
                    if (_pending.Count >= 24)
                    {
                        // 队列堆积时丢弃新数据，保证实时性。
                        return;
                    }
                    var length = payload.Length - 8;
                    var dataPtr = Marshal.AllocHGlobal(length);
                    Marshal.Copy(payload, 8, dataPtr, length);
                    var headerPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
                    var header = new WAVEHDR { lpData = dataPtr, dwBufferLength = (uint)length };
                    Marshal.StructureToPtr(header, headerPtr, false);
                    if (waveOutPrepareHeader(_handle, headerPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR))) != 0)
                    {
                        Marshal.FreeHGlobal(headerPtr);
                        Marshal.FreeHGlobal(dataPtr);
                        return;
                    }
                    if (waveOutWrite(_handle, headerPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR))) != 0)
                    {
                        waveOutUnprepareHeader(_handle, headerPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                        Marshal.FreeHGlobal(headerPtr);
                        Marshal.FreeHGlobal(dataPtr);
                        return;
                    }
                    _pending.Add(new PendingBuffer { Header = headerPtr, Data = dataPtr });
                }
                catch
                {
                    _broken = true;
                    CloseDevice();
                }
            }
        }

        private void Open(int channels, int sampleRate)
        {
            CloseDevice();
            var format = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = (ushort)channels,
                nSamplesPerSec = (uint)sampleRate,
                wBitsPerSample = 16,
                nBlockAlign = (ushort)(channels * 2),
                nAvgBytesPerSec = (uint)(sampleRate * channels * 2),
                cbSize = 0
            };
            IntPtr handle;
            if (waveOutOpen(out handle, WAVE_MAPPER, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
            {
                _broken = true;
                return;
            }
            _handle = handle;
            _channels = channels;
            _sampleRate = sampleRate;
        }

        private void Reclaim()
        {
            for (var i = _pending.Count - 1; i >= 0; i--)
            {
                var item = _pending[i];
                var header = (WAVEHDR)Marshal.PtrToStructure(item.Header, typeof(WAVEHDR));
                if ((header.dwFlags & WHDR_DONE) == 0)
                {
                    continue;
                }
                waveOutUnprepareHeader(_handle, item.Header, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                Marshal.FreeHGlobal(item.Header);
                Marshal.FreeHGlobal(item.Data);
                _pending.RemoveAt(i);
            }
        }

        private void CloseDevice()
        {
            if (_handle != IntPtr.Zero)
            {
                try
                {
                    waveOutReset(_handle);
                }
                catch
                {
                }
                foreach (var item in _pending)
                {
                    try
                    {
                        waveOutUnprepareHeader(_handle, item.Header, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                    }
                    catch
                    {
                    }
                    Marshal.FreeHGlobal(item.Header);
                    Marshal.FreeHGlobal(item.Data);
                }
                _pending.Clear();
                try
                {
                    waveOutClose(_handle);
                }
                catch
                {
                }
            }
            _handle = IntPtr.Zero;
            _channels = 0;
            _sampleRate = 0;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                CloseDevice();
            }
        }

        private sealed class PendingBuffer
        {
            public IntPtr Header;
            public IntPtr Data;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern int waveOutOpen(out IntPtr hWaveOut, uint uDeviceID, ref WAVEFORMATEX lpFormat,
            IntPtr dwCallback, IntPtr dwInstance, uint dwFlags);

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern int waveOutReset(IntPtr hwo);

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern int waveOutClose(IntPtr hwo);
    }
}
