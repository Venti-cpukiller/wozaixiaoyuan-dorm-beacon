using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DormBeacon;

internal sealed class TriggerSettings
{
    public bool Enabled { get; set; } = true;
    public bool AutoStart { get; set; } = true;
    public int OnHour { get; set; } = 22;
    public int OnMinute { get; set; } = 0;
    public int OffHour { get; set; } = 23;
    public int OffMinute { get; set; } = 0;
}

internal sealed class AppSettings
{
    /// <summary>Placeholder UUID. Replace it with the UUID your own school's
    /// beacon broadcasts (read it with the in-app "read real beacon" scan
    /// while standing under the corridor device, or get it from your school).</summary>
    public const string PlaceholderUuid = "00000000-0000-0000-0000-000000000000";

    public string Uuid { get; set; } = PlaceholderUuid;
    public int Major { get; set; } = 1;
    public int Minor { get; set; } = 1;
    public int TxPower { get; set; } = -59;
    public int Company { get; set; } = 0x004C;
    public TriggerSettings Trigger { get; set; } = new TriggerSettings();

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Directory that holds the running exe (for a real single-file publish
    /// AppContext.BaseDirectory is the exe folder, but use ProcessPath to be safe).</summary>
    public static string ExeDirectory
    {
        get
        {
            try
            {
                var p = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(p)) return Path.GetDirectoryName(p);
            }
            catch { }
            return AppContext.BaseDirectory;
        }
    }

    /// <summary>Portable by default: settings.json lives next to the exe.
    /// If the exe folder is read-only, the LocalApplicationData folder is used.</summary>
    public static string ConfigDirectory
    {
        get
        {
            string exeDir = ExeDirectory;
            if (!IsDirectoryWritable(exeDir))
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string fallback = Path.Combine(baseDir, "DormBeacon");
                try { Directory.CreateDirectory(fallback); } catch { }
                return fallback;
            }
            return exeDir;
        }
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    public static string EffectiveConfigPath => Path.Combine(ConfigDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(EffectiveConfigPath))
            {
                var json = File.ReadAllText(EffectiveConfigPath, Encoding.UTF8);
                var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (s != null)
                {
                    s.Trigger ??= new TriggerSettings();
                    s.Normalize();
                    return s;
                }
            }
        }
        catch
        {
            // fall through to defaults
        }

        var def = new AppSettings();
        try { def.Save(); } catch { }
        return def;
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Uuid)) Uuid = PlaceholderUuid;
        Uuid = Uuid.Trim().ToUpperInvariant();
        Major = Math.Clamp(Major, 0, 65535);
        Minor = Math.Clamp(Minor, 0, 65535);
        TxPower = Math.Clamp(TxPower, -128, 127);
        if (Company <= 0 || Company > 0xFFFF) Company = 0x004C;
        Trigger ??= new TriggerSettings();
        Trigger.OnHour = Math.Clamp(Trigger.OnHour, 0, 23);
        Trigger.OnMinute = Math.Clamp(Trigger.OnMinute, 0, 59);
        Trigger.OffHour = Math.Clamp(Trigger.OffHour, 0, 23);
        Trigger.OffMinute = Math.Clamp(Trigger.OffMinute, 0, 59);
    }

    public void Save()
    {
        Normalize();
        var candidates = new List<string> { EffectiveConfigPath };
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DormBeacon", "settings.json");
        if (!candidates.Contains(local, StringComparer.OrdinalIgnoreCase)) candidates.Add(local);
        string temp = Path.Combine(Path.GetTempPath(), "DormBeacon-settings.json");
        if (!candidates.Contains(temp, StringComparer.OrdinalIgnoreCase)) candidates.Add(temp);

        Exception last = null;
        foreach (var p in candidates)
        {
            try
            {
                var dir = Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(p, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
                return;
            }
            catch (Exception ex) { last = ex; }
        }
        if (last != null) throw last;
    }

    public IDictionary<string, string> ToArguments()
    {
        var d = new Dictionary<string, string>
        {
            ["--uuid"] = Uuid,
            ["--major"] = Major.ToString(),
            ["--minor"] = Minor.ToString(),
            ["--txpower"] = TxPower.ToString(),
            ["--company"] = "0x" + Company.ToString("X4")
        };
        return d;
    }
}
