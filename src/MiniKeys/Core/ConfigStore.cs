using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace MiniKeys.Core;

public static class ConfigStore
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MiniKeys");
    public static string FilePath => Path.Combine(Folder, "config.json");

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    static int _suspend = 1; // dirty tracking is off until Load() finishes
    static Timer? _timer;
    public static Config Current { get; private set; } = new();
    public static event Action? Saved;

    public static void MarkDirty()
    {
        if (Volatile.Read(ref _suspend) > 0) return;
        _timer ??= new Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
        _timer.Change(600, Timeout.Infinite);
    }

    public static Config Load()
    {
        Interlocked.Exchange(ref _suspend, 1);
        try
        {
            Config? cfg = null;
            _loadFailed = false;
            if (File.Exists(FilePath))
            {
                string? json = null;
                // The file can be busy for a moment (another MiniKeys process saving it): retry instead of giving up.
                for (int attempt = 0; attempt < 10 && json == null; attempt++)
                {
                    try { json = File.ReadAllText(FilePath); }
                    catch (IOException) { Thread.Sleep(150); }
                }
                try
                {
                    if (json == null) throw new IOException("config.json stayed locked");
                    cfg = JsonSerializer.Deserialize<Config>(json, Options);
                }
                catch (Exception ex)
                {
                    Log.Error("config load", ex);
                    // Never let the starter setup overwrite a real config we merely failed to read.
                    _loadFailed = true;
                    try { File.Copy(FilePath, FilePath + ".unreadable-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { }
                }
                if (cfg != null)
                    Log.Info($"config: loaded {FilePath} ({cfg.Profiles.Count} profile(s), {cfg.Profiles.Sum(p => p.Modes.Count)} mode(s), {cfg.OnboardLayouts.Count} on-board layout(s))");
            }
            else Log.Info($"config: no {FilePath} yet, starting with the starter setup");
            cfg ??= Defaults.Create();
            Repair(cfg);
            Current = cfg;
            return cfg;
        }
        finally { Interlocked.Exchange(ref _suspend, 0); }
    }

    static void Repair(Config cfg)
    {
        if (!cfg.Profiles.Any(p => p.IsDefault))
        {
            if (cfg.Profiles.Count == 0) cfg.Profiles.Add(Defaults.DefaultProfile());
            else cfg.Profiles[0].IsDefault = true;
        }
        foreach (var p in cfg.Profiles)
            if (p.Modes.Count == 0) p.Modes.Add(new Mode { Name = "Main" });
    }

    static bool _loadFailed;
    static readonly object SaveGate = new();
    const int Backups = 3;

    public static void Save()
    {
        if (_loadFailed)
        {
            Log.Info("config: not saving, because the existing config.json couldn't be read (it is kept as it is)");
            return;
        }
        try
        {
            lock (SaveGate)
            {
                Directory.CreateDirectory(Folder);
                var json = JsonSerializer.Serialize(Current, Options);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json);
                // Rolling backups: config.prev1.json is the version before this save, prev3 the oldest.
                if (File.Exists(FilePath) && File.ReadAllText(FilePath) != json)
                {
                    for (int i = Backups; i > 1; i--)
                    {
                        var older = BackupPath(i - 1);
                        if (File.Exists(older)) File.Copy(older, BackupPath(i), true);
                    }
                    File.Copy(FilePath, BackupPath(1), true);
                }
                File.Move(tmp, FilePath, true);
            }
            Saved?.Invoke();
        }
        catch (Exception ex) { Log.Error("config save", ex); }
    }

    static string BackupPath(int n) => Path.Combine(Folder, $"config.prev{n}.json");

    public static string ToJson<T>(T obj) => JsonSerializer.Serialize(obj, Options);

    public static T? FromJson<T>(string json)
    {
        Interlocked.Increment(ref _suspend);
        try { return JsonSerializer.Deserialize<T>(json, Options); }
        finally { Interlocked.Decrement(ref _suspend); }
    }

    public static T DeepClone<T>(T obj)
    {
        Interlocked.Increment(ref _suspend);
        try { return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(obj, Options), Options)!; }
        finally { Interlocked.Decrement(ref _suspend); }
    }
}
