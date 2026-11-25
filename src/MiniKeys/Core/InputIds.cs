using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MiniKeys.Core;

public enum KeyboardModel { Keys3Knob1, Keys6Knob1, Keys12Knob2 }

/// <summary>Physical inputs on the mini keyboard. 1..12 are keys, 13..18 are knob actions.</summary>
public static class InputIds
{
    public static int KeyCount(KeyboardModel m) => m switch { KeyboardModel.Keys3Knob1 => 3, KeyboardModel.Keys6Knob1 => 6, _ => 12 };
    public static int KnobCount(KeyboardModel m) => m == KeyboardModel.Keys12Knob2 ? 2 : 1;

    /// <summary>The inputs that physically exist on this model.</summary>
    public static IReadOnlyList<int> For(KeyboardModel m) =>
        Enumerable.Range(1, KeyCount(m)).Concat(Enumerable.Range(13, 3 * KnobCount(m))).ToArray();

    public static string ModelName(KeyboardModel m) => m switch
    {
        KeyboardModel.Keys3Knob1 => "3 keys + 1 knob",
        KeyboardModel.Keys6Knob1 => "6 keys + 1 knob",
        _ => "12 keys + 2 knobs"
    };

    public const int Knob1Left = 13, Knob1Press = 14, Knob1Right = 15, Knob2Left = 16, Knob2Press = 17, Knob2Right = 18;
    public static readonly IReadOnlyList<int> All = Enumerable.Range(1, 18).ToArray();
    public static int Count => All.Count;
    public static bool IsKnob(int id) => id >= 13;
    public static bool IsRotation(int id) => id is Knob1Left or Knob1Right or Knob2Left or Knob2Right;

    public static string Name(int id) => id switch
    {
        <= 12 => $"Key {id}",
        Knob1Left => "Knob 1 ⟲ left",
        Knob1Press => "Knob 1 press",
        Knob1Right => "Knob 1 ⟳ right",
        Knob2Left => "Knob 2 ⟲ left",
        Knob2Press => "Knob 2 press",
        Knob2Right => "Knob 2 ⟳ right",
        _ => $"Input {id}"
    };
}

public static class Log
{
    static readonly object Gate = new();
    public static string FilePath => Path.Combine(ConfigStore.Folder, "minikeys.log");
    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string where, Exception ex) => Write("ERROR", $"{where}: {ex}");
    static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigStore.Folder);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
