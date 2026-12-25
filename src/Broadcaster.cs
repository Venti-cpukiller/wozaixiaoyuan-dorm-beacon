using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace DormBeacon;

/// <summary>
/// Runs inside the GUI process or a standalone --broadcast process.
/// Exposes a simple state machine that the UI polls.
/// Cross-process control: named mutex "Local\DormBeacon_Broadcasting" ensures a
/// single broadcaster; named event "Local\DormBeacon_Stop" stops it (used by
/// Task Scheduler's --stop action and by taskkill-free automation).
/// </summary>
internal static class Broadcaster
{
    private const string StopEventName = @"Local\DormBeacon_Stop";
    private const string BroadcastSemaphoreName = @"Local\DormBeacon_Broadcasting";

    private static readonly object Gate = new();
    private static CancellationTokenSource _cts;
    private static Task _task;
    private static Semaphore _broadcastSemaphore;
    private static EventWaitHandle _stopEvent;
    private static Task _stopListener;
    private static readonly ManualResetEventSlim StopRequested = new(false);

    public static volatile string State = "已停止";
    public static volatile string Detail = "";
    public static volatile string LastError = "";
    public static volatile string ActiveConfig = "";
    public static DateTime LastStartAt = DateTime.MinValue;

    public static bool IsRunning
    {
        get
        {
            lock (Gate) return _task != null && !_task.IsCompleted;
        }
    }

    public static bool ExternalBroadcastRunning()
    {
        try
        {
            using var s = Semaphore.OpenExisting(BroadcastSemaphoreName);
            if (s.WaitOne(0))
            {
                s.Release();
                return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool SendStopSignal()
    {
        try
        {
            using var ev = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName);
            ev.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool Start(AppSettings settings, out string error)
    {
        error = "";
        lock (Gate)
        {
            if (_task != null && !_task.IsCompleted)
            {
                error = "广播已在运行";
                return false;
            }

            Semaphore m = null;
            try
            {
                m = new Semaphore(1, 1, BroadcastSemaphoreName);
                if (!m.WaitOne(0))
                {
                    m.Dispose();
                    error = "已有广播进程在运行（可能由系统计划任务启动）";
                    return false;
                }
            }
            catch (Exception ex)
            {
                try { m?.Dispose(); } catch { }
                error = "无法获取广播互斥锁: " + ex.Message;
                return false;
            }

            _broadcastSemaphore = m;

            try
            {
                _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName);
                _stopEvent.Reset();
            }
            catch { _stopEvent = null; }

            _cts = new CancellationTokenSource();
            StopRequested.Reset();
            var cfg = settings;
            _task = Task.Run(() => RunAsync(cfg, _cts.Token));

            if (_stopEvent != null)
            {
                var ev = _stopEvent;
                var cts = _cts;
                _stopListener = Task.Run(() =>
                {
                    try
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            if (ev.WaitOne(300))
                            {
                                ev.Reset();
                                RequestStop();
                                break;
                            }
                        }
                    }
                    catch { }
                });
            }
        }
        return true;
    }

    public static void RequestStop()
    {
        lock (Gate)
        {
            StopRequested.Set();
            try { _cts?.Cancel(); } catch { }
        }
    }

    public static bool WaitForStop(int ms)
    {
        Task t;
        lock (Gate) t = _task;
        if (t == null) return true;
        try { return t.Wait(ms); } catch { return true; }
    }

    private static async Task RunAsync(AppSettings settings, CancellationToken token)
    {
        State = "启动中";
        LastError = "";
        ActiveConfig = string.Format("UUID={0}  Major={1}  Minor={2}  TxPower={3}",
            settings.Uuid, settings.Major, settings.Minor, settings.TxPower);

        BluetoothLEAdvertisementPublisher pub = null;
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter == null)
            {
                LastError = "未找到 BLE 适配器";
                State = "失败";
                return;
            }

            pub = new BluetoothLEAdvertisementPublisher();
            var md = new BluetoothLEManufacturerData { CompanyId = (ushort)settings.Company };
            var w = new DataWriter();
            w.WriteBytes(BuildIBeaconPayload(settings));
            md.Data = w.DetachBuffer();
            pub.Advertisement.ManufacturerData.Add(md);

            bool started = false;
            pub.StatusChanged += (s, e) =>
            {
                try
                {
                    if (e.Status == BluetoothLEAdvertisementPublisherStatus.Started)
                    {
                        started = true;
                        State = "广播中";
                        Detail = "Started";
                    }
                    else if (e.Status == BluetoothLEAdvertisementPublisherStatus.Stopped)
                    {
                        if (e.Error != BluetoothError.Success)
                        {
                            LastError = "广播被系统停止: " + e.Error;
                        }
                        State = "已停止";
                    }
                }
                catch { }
            };

            pub.Start();
            LastStartAt = DateTime.Now;
            State = "启动中";
            await Task.Delay(1500);

            if (!started && pub.Status != BluetoothLEAdvertisementPublisherStatus.Started)
            {
                LastError = "广播未能启动 (Status=" + pub.Status + ")";
                State = "失败";
            }
            else
            {
                Detail = "存活 " + pub.Status;
                State = "广播中";
            }

            while (!token.IsCancellationRequested && !StopRequested.Wait(0))
            {
                await Task.Delay(500, token);
            }
        }
        catch (OperationCanceledException)
        {
            // normal stop
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            State = "失败";
        }
        finally
        {
            try { pub?.Stop(); } catch { }
            State = "已停止";
            Detail = "";
            ReleaseResources();
        }
    }

    private static void ReleaseResources()
    {
        lock (Gate)
        {
            try { _broadcastSemaphore?.Release(); } catch { }
            try { _broadcastSemaphore?.Dispose(); } catch { }
            _broadcastSemaphore = null;
            try { _stopEvent?.Dispose(); } catch { }
            _stopEvent = null;
            try { _cts?.Dispose(); } catch { }
            _cts = null;
            _stopListener = null;
        }
    }

    /// <summary>CLI broadcast mode (used by Task Scheduler): runs until the stop
    /// event fires or the process is terminated.</summary>
    public static int RunBlocking(AppSettings settings)
    {
        if (!Start(settings, out var err))
        {
            // already broadcasting (e.g. GUI is running with broadcast on): exit quietly
            return 0;
        }
        while (IsRunning)
        {
            Thread.Sleep(300);
        }
        WaitForStop(5000);
        return 0;
    }

    public static byte[] BuildIBeaconPayload(AppSettings s)
    {
        var b = new byte[23];
        b[0] = 0x02;
        b[1] = 0x15;
        var uuidBytes = ParseUuid(s.Uuid);
        Array.Copy(uuidBytes, 0, b, 2, 16);
        b[18] = (byte)((s.Major >> 8) & 0xFF);
        b[19] = (byte)(s.Major & 0xFF);
        b[20] = (byte)((s.Minor >> 8) & 0xFF);
        b[21] = (byte)(s.Minor & 0xFF);
        b[22] = (byte)(sbyte)Math.Clamp(s.TxPower, -128, 127);
        return b;
    }

    private static byte[] ParseUuid(string uuid)
    {
        var hex = uuid.Replace("-", "").Replace(":", "").Replace("{", "").Replace("}", "").Trim();
        if (hex.Length != 32) throw new ArgumentException("UUID 格式不正确");
        var bytes = new byte[16];
        for (int i = 0; i < 16; i++)
            bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return bytes;
    }
}
