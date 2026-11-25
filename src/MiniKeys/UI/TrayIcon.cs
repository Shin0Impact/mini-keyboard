using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using MiniKeys.Core;

namespace MiniKeys.UI;

/// <summary>Notification-area icon with quick access to modes, profiles, pause and stop.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon _icon;
    readonly Engine _engine;
    readonly Config _cfg;
    readonly Action _open, _exit;

    public TrayIcon(Engine engine, Config cfg, Action open, Action exit)
    {
        _engine = engine; _cfg = cfg; _open = open; _exit = exit;
        var menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkColors()), ShowImageMargin = false, ShowCheckMargin = true };
        menu.Opening += (_, _) => Build(menu);
        Icon appIcon;
        try { appIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application; }
        catch { appIcon = SystemIcons.Application; }
        _icon = new NotifyIcon { Icon = appIcon, Visible = true, ContextMenuStrip = menu, Text = "MiniKeys" };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _open(); };
        Build(menu);
    }

    ToolStripMenuItem Item(string text, Action onClick, bool isChecked = false, bool enabled = true)
    {
        var i = new ToolStripMenuItem(text) { Checked = isChecked, Enabled = enabled, ForeColor = Color.FromArgb(0xE9, 0xEB, 0xF3) };
        i.Click += (_, _) => onClick();
        return i;
    }

    void Build(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var profile = _engine.ActiveProfile;
        var mode = _engine.ActiveMode;
        menu.Items.Add(new ToolStripLabel($"{profile.Name}  ·  {mode?.Name ?? "-"}") { ForeColor = Color.FromArgb(0x98, 0xA1, 0xB6) });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Open MiniKeys", _open));

        var modes = new ToolStripMenuItem("Mode") { ForeColor = Color.FromArgb(0xE9, 0xEB, 0xF3) };
        for (int i = 0; i < profile.Modes.Count; i++)
        {
            int idx = i;
            modes.DropDownItems.Add(Item(profile.Modes[i].Name, () => _engine.SetMode(profile, idx), idx == _engine.ActiveModeIndex));
        }
        menu.Items.Add(modes);

        var profiles = new ToolStripMenuItem("Profile") { ForeColor = Color.FromArgb(0xE9, 0xEB, 0xF3) };
        profiles.DropDownItems.Add(Item("Automatic (follow focused app)", () => _engine.LockProfile(null), _engine.LockedProfile == null));
        profiles.DropDownItems.Add(new ToolStripSeparator());
        foreach (var p in _cfg.Profiles.ToList())
            profiles.DropDownItems.Add(Item(p.Name, () => _engine.LockProfile(p), _engine.LockedProfile == p));
        menu.Items.Add(profiles);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Pause all macros", () => _engine.Paused = !_engine.Paused, _engine.Paused));
        menu.Items.Add(Item("Let go of held keys && buttons", _engine.ReleaseAllHeld));
        menu.Items.Add(Item($"Stop running macros ({_engine.RunningCount})", _engine.StopAll, false, _engine.RunningCount > 0));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Exit", _exit));
        foreach (var dd in new[] { modes, profiles }) dd.DropDown.Renderer = menu.Renderer;
    }

    public void UpdateText()
    {
        var t = $"MiniKeys – {_engine.ActiveProfile.Name} · {_engine.ActiveMode?.Name}{(_engine.Paused ? " (paused)" : "")}";
        _icon.Text = t.Length > 63 ? t[..63] : t;
    }

    public bool Visible { get => _icon.Visible; set => _icon.Visible = value; }

    public void Notify(string title, string text) => _icon.ShowBalloonTip(2500, title, text, ToolTipIcon.Info);

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(0x1B, 0x1F, 0x2B), Hover = Color.FromArgb(0x2A, 0x30, 0x44), Line = Color.FromArgb(0x2A, 0x30, 0x44);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Line;
        public override Color CheckBackground => Color.FromArgb(0x7C, 0x5C, 0xFF);
        public override Color CheckSelectedBackground => Color.FromArgb(0x7C, 0x5C, 0xFF);
        public override Color CheckPressedBackground => Color.FromArgb(0x7C, 0x5C, 0xFF);
    }
}
