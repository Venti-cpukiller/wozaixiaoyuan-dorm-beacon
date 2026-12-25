using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Radios;

namespace DormBeacon;

internal sealed class EnvItem
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Level { get; set; } = "info"; // ok | warn | fail | info
}

internal sealed class EnvCheckResult
{
    public bool Passed { get; set; }
    public string Machine { get; set; } = "";
    public string Time { get; set; } = "";
    public string AdapterAddress { get; set; } = "";
    public List<EnvItem> Items { get; set; } = new();
    public string Summary { get; set; } = "";
}

/// <summary>
/// First-run / on-demand environment check. A computer can only broadcast an
/// iBeacon when its Bluetooth adapter supports the BLE Peripheral role. Many
/// laptops do not, which is the main reason a copied "portable" build cannot
/// send the signal on another machine.
/// </summary>
internal static class EnvCheck
{
    public const int MinBuild = 19041; // Windows 10 2004 (needed by the WinRT BLE publisher surface)
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string MarkerPath => Path.Combine(AppSettings.ConfigDirectory, "env-check.json");

    public static bool IsFirstRunOnThisMachine()
    {
        try
        {
            if (File.Exists(MarkerPath))
            {
                var m = JsonSerializer.Deserialize<EnvCheckResult>(File.ReadAllText(MarkerPath), JsonOptions);
                if (m != null && string.Equals(m.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        catch { }
        return true;
    }

    public static void SaveMarker(EnvCheckResult r)
    {
        r.Machine = Environment.MachineName;
        r.Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            File.WriteAllText(MarkerPath, JsonSerializer.Serialize(r, JsonOptions));
        }
        catch { }
    }

    public static async Task<EnvCheckResult> RunAsync()
    {
        var r = new EnvCheckResult { Machine = Environment.MachineName };

        // OS
        var os = RuntimeInformation.OSDescription;
        int build = Environment.OSVersion.Version.Build;
        Add(r, "操作系统", os + " (build " + build + ")", build >= MinBuild ? "ok" : "fail");

        Add(r, "进程位数", Environment.Is64BitProcess ? "64 位" : "32 位（需要 64 位程序）",
            Environment.Is64BitProcess ? "ok" : "fail");

        // Bluetooth support service
        try
        {
            using var sc = new ServiceController("bthserv");
            bool running = sc.Status == ServiceControllerStatus.Running;
            Add(r, "蓝牙支持服务 (bthserv)", sc.Status.ToString(), running ? "ok" : "warn");
        }
        catch (Exception ex)
        {
            Add(r, "蓝牙支持服务 (bthserv)", "无法读取: " + ex.Message, "warn");
        }

        // Radio switch
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var bt = radios.FirstOrDefault(x => x.Kind == RadioKind.Bluetooth);
            if (bt == null) Add(r, "蓝牙无线电", "未找到", "warn");
            else Add(r, "蓝牙无线电", bt.Name + " - " + bt.State, bt.State == RadioState.On ? "ok" : "warn");
        }
        catch (Exception ex)
        {
            Add(r, "蓝牙无线电", "查询失败: " + ex.Message, "warn");
        }

        // BLE adapter capabilities (the critical part)
        BluetoothAdapter adapter = null;
        try { adapter = await BluetoothAdapter.GetDefaultAsync(); }
        catch (Exception ex) { Add(r, "BLE 适配器", "查询失败: " + ex.Message, "fail"); }

        if (adapter == null)
        {
            Add(r, "BLE 适配器", "未找到支持低功耗蓝牙的适配器", "fail");
        }
        else
        {
            r.AdapterAddress = adapter.BluetoothAddress.ToString("X12");
            Add(r, "BLE 适配器", "Bluetooth " + r.AdapterAddress, "ok");
            Add(r, "低功耗蓝牙 (BLE)", adapter.IsLowEnergySupported ? "支持" : "不支持",
                adapter.IsLowEnergySupported ? "ok" : "fail");
            Add(r, "外围角色 Peripheral", adapter.IsPeripheralRoleSupported ? "支持（可以广播）" : "不支持（无法广播）",
                adapter.IsPeripheralRoleSupported ? "ok" : "fail");
            Add(r, "中心角色 Central", adapter.IsCentralRoleSupported ? "支持（可扫描真信标）" : "不支持（无法扫描）",
                adapter.IsCentralRoleSupported ? "ok" : "warn");
            Add(r, "扩展广播", adapter.IsExtendedAdvertisingSupported ? "支持" : "不支持（普通 iBeacon 不需要）", "info");
            try { Add(r, "广播数据上限", adapter.MaxAdvertisementDataLength + " 字节", "info"); } catch { }
        }

        r.Passed = r.Items.All(i => i.Level != "fail");
        r.Summary = r.Passed
            ? "此电脑支持 BLE 广播，可以用于签到信号发射"
            : "此电脑存在不满足项，可能无法正常广播";
        return r;
    }

    private static void Add(EnvCheckResult r, string name, string value, string level)
    {
        r.Items.Add(new EnvItem { Name = name, Value = value, Level = level });
    }
}
