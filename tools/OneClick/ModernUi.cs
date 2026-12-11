using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Nikke.OneClick;

internal enum StatusKind { Neutral, Good, Warning, Bad }

/// <summary>Palette for Windows light, dark and high-contrast modes.</summary>
internal sealed class Theme
{
    internal bool Dark { get; private init; }
    internal Color Background { get; private init; }
    internal Color Surface { get; private init; }
    internal Color SurfaceHover { get; private init; }
    internal Color Border { get; private init; }
    internal Color Text { get; private init; }
    internal Color TextSecondary { get; private init; }
    internal Color TextTertiary { get; private init; }
    internal Color Banner { get; private init; }
    internal Color BannerText { get; private init; }
    internal Color BannerCaption { get; private init; }
    internal Color Accent { get; private init; }
    internal Color OnAccent { get; private init; }
    internal Color Good { get; private init; }
    internal Color Warning { get; private init; }
    internal Color Bad { get; private init; }

    internal Color StatusColor(StatusKind kind) => kind switch
    {
        StatusKind.Good => Good,
        StatusKind.Warning => Warning,
        StatusKind.Bad => Bad,
        _ => TextTertiary
    };

    internal static Theme FromSystem(bool? forceDark = null)
    {
        bool dark = forceDark ?? ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme") == 0;
        bool highContrast = SystemInformation.HighContrast;
        Color accent = highContrast ? SystemColors.Highlight : dark ? Color.FromArgb(98, 190, 236) : Color.FromArgb(11, 99, 150);
        return new Theme
        {
            Dark = dark,
            Background = highContrast ? SystemColors.Window : dark ? Color.FromArgb(24, 26, 30) : Color.FromArgb(244, 245, 247),
            Surface = highContrast ? SystemColors.Window : dark ? Color.FromArgb(34, 37, 43) : Color.FromArgb(255, 255, 255),
            SurfaceHover = highContrast ? SystemColors.Window : dark ? Color.FromArgb(44, 48, 55) : Color.FromArgb(235, 239, 243),
            Border = highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(72, 78, 88) : Color.FromArgb(205, 210, 217),
            Text = highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(240, 242, 245) : Color.FromArgb(27, 31, 37),
            TextSecondary = highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(194, 200, 209) : Color.FromArgb(74, 82, 93),
            TextTertiary = highContrast ? SystemColors.GrayText : dark ? Color.FromArgb(152, 160, 171) : Color.FromArgb(95, 103, 114),
            Banner = highContrast ? SystemColors.Window : Color.FromArgb(20, 23, 28),
            BannerText = highContrast ? SystemColors.WindowText : Color.FromArgb(255, 255, 255),
            BannerCaption = highContrast ? SystemColors.WindowText : Color.FromArgb(120, 205, 245),
            Accent = accent,
            OnAccent = highContrast ? SystemColors.HighlightText : dark ? Color.FromArgb(10, 34, 48) : Color.FromArgb(255, 255, 255),
            Good = highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(171, 222, 173) : Color.FromArgb(42, 107, 52),
            Warning = highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(244, 207, 129) : Color.FromArgb(127, 76, 12),
            Bad = highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(255, 173, 172) : Color.FromArgb(155, 43, 39),
        };
    }

    private static int? ReadDword(string key, string name)
    {
        try
        {
            using var settings = Registry.CurrentUser.OpenSubKey(key);
            return settings?.GetValue(name) as int?;
        }
        catch { return null; }
    }

    internal static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

internal static class Fonts
{
    // The UI is Chinese: Microsoft YaHei UI keeps CJK, Latin and digits at one size; Segoe UI
    // would hand CJK to a fallback font with different metrics.
    private static readonly string Family = Installed("Microsoft YaHei UI") ? "Microsoft YaHei UI" : "Segoe UI";

    internal static Font Body() => new(Family, 9.75f);
    internal static Font Small() => new(Family, 9f);
    internal static Font Strong() => new(Family, 9.75f, FontStyle.Bold);
    internal static Font CardTitle() => new(Family, 11.25f, FontStyle.Bold);
    internal static Font Title() => new(Family, 22f, FontStyle.Bold);

    private static bool Installed(string name)
    {
        using var fonts = new InstalledFontCollection();
        return fonts.Families.Any(f => f.Name == name);
    }
}

internal static class Native
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public int Size; public IntPtr Window; public int Flags, Count, Timeout; }
    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    /// <summary>Flashes the taskbar button until the window is opened.</summary>
    internal static void Flash(IntPtr window)
    {
        var info = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = window, Flags = 2 | 12 }; // FLASHW_TRAY | FLASHW_TIMERNOFG
        FlashWindowEx(ref info);
    }

    /// <summary>Dark title bar, Mica title-bar backdrop and rounded corners on Windows 11; ignored elsewhere.</summary>
    internal static void StyleWindow(IntPtr hwnd, bool dark)
    {
        try
        {
            int darkMode = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref darkMode, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
            int round = 2;
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));      // DWMWA_WINDOW_CORNER_PREFERENCE = round
            int mica = 2;
            DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int));       // DWMWA_SYSTEMBACKDROP_TYPE = Mica
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}

internal static class Draw
{
    internal static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static readonly StringFormat WrapFormat = new(StringFormatFlags.LineLimit);

    internal static int WrappedHeight(Graphics graphics, string text, Font font, int width)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return (int)Math.Ceiling(graphics.MeasureString(text, font, width, WrapFormat).Height) + 2;
    }

    internal static void WrappedText(Graphics graphics, string text, Font font, Rectangle bounds, Color color)
    {
        using var brush = new SolidBrush(color);
        graphics.DrawString(text, font, brush, bounds, WrapFormat);
    }

    internal static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }
}

internal sealed class WrapLabel : Label
{
    internal WrapLabel()
    {
        UseMnemonic = false;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    internal int MeasureHeight(Graphics graphics, int width) => Draw.WrappedHeight(graphics, Text, Font, width);

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Text.Length > 0)
            Draw.WrappedText(e.Graphics, Text, Font, ClientRectangle, ForeColor);
    }
}
/// <summary>Selectable server card: radio mark, title, description and a status dot.</summary>
internal sealed class ServerCard : Control
{
    private Theme theme = Theme.FromSystem();
    private bool selected, hover;
    private string description = "", status = "";
    private StatusKind statusKind;

    internal event EventHandler? SelectedChanged;
    internal event EventHandler? ContentChanged;

    internal ServerCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.RadioButton;
    }

    internal bool Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            Invalidate();
            SelectedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal string Description
    {
        get => description;
        set
        {
            description = value;
            UpdateDescription();
        }
    }

    internal void SetStatus(string text, StatusKind kind)
    {
        if (status == text && statusKind == kind) return;
        status = text;
        statusKind = kind;
        UpdateDescription();
    }

    private void UpdateDescription()
    {
        AccessibleDescription = status.Length == 0 ? description : $"{description}。{status}";
        ContentChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new CardAccessibility(this);

    private sealed class CardAccessibility(ServerCard owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleStates State =>
            base.State | (owner.Selected ? AccessibleStates.Checked : AccessibleStates.None);

        public override string? DefaultAction => "选择服务器";

        public override void DoDefaultAction()
        {
            if (owner.Enabled) owner.Selected = true;
        }
    }

    internal int MeasureHeight(Graphics graphics, int width)
    {
        using var titleFont = Fonts.CardTitle();
        using var bodyFont = Fonts.Small();
        var (_, _, _, height) = TextLayout(graphics, width, titleFont, bodyFont);
        return height;
    }

    private (Rectangle Title, Rectangle Description, Rectangle Status, int Height) TextLayout(
        Graphics graphics, int width, Font titleFont, Font bodyFont)
    {
        int pad = LogicalToDeviceUnits(15);
        int titleX = pad + LogicalToDeviceUnits(28);
        int titleWidth = Math.Max(1, width - titleX - pad);
        int lineWidth = Math.Max(1, width - 2 * pad);
        int statusX = pad + LogicalToDeviceUnits(15);
        int statusWidth = Math.Max(1, width - statusX - pad);
        var titleRect = new Rectangle(titleX, pad, titleWidth, Draw.WrappedHeight(graphics, Text, titleFont, titleWidth));
        var descRect = new Rectangle(pad, titleRect.Bottom + LogicalToDeviceUnits(5), lineWidth,
            Draw.WrappedHeight(graphics, description, bodyFont, lineWidth));
        var statusRect = new Rectangle(statusX, descRect.Bottom + LogicalToDeviceUnits(8), statusWidth,
            Draw.WrappedHeight(graphics, status, bodyFont, statusWidth));
        return (titleRect, descRect, statusRect, (status.Length > 0 ? statusRect.Bottom : descRect.Bottom) + pad);
    }

    internal void ApplyTheme(Theme t) { theme = t; BackColor = t.Background; Invalidate(); }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && Enabled && ClientRectangle.Contains(e.Location)) { Focus(); Selected = true; }
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter && Enabled)
        {
            e.SuppressKeyPress = true;
            Selected = true;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Draw.Smooth(g);
        g.Clear(theme.Background);
        float s = DeviceDpi / 96f;
        float stroke = (selected ? 2f : 1f) * s;
        var box = new RectangleF(stroke / 2, stroke / 2, Width - stroke - 1, Height - stroke - 1);
        Color fill = selected ? Theme.Mix(theme.Surface, theme.Accent, theme.Dark ? 0.10 : 0.06)
                              : hover && Enabled ? theme.SurfaceHover : theme.Surface;
        using (var path = Draw.Rounded(box, 8 * s))
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
            using var pen = new Pen(selected ? theme.Accent : theme.Border, stroke);
            g.DrawPath(pen, path);
        }
        if (Focused && ShowFocusCues)
        {
            var focus = RectangleF.Inflate(box, -4 * s, -4 * s);
            using var path = Draw.Rounded(focus, 6 * s);
            using var pen = new Pen(theme.Text, 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, path);
        }

        float pad = LogicalToDeviceUnits(15), mark = LogicalToDeviceUnits(18);
        Color text = Enabled ? theme.Text : theme.TextTertiary;
        Color secondary = Enabled ? theme.TextSecondary : theme.TextTertiary;
        using var titleFont = Fonts.CardTitle();
        using var bodyFont = Fonts.Small();
        var (titleRect, descRect, statusRect, _) = TextLayout(g, Width, titleFont, bodyFont);
        var markRect = new RectangleF(pad, pad + Math.Max(0, (titleFont.GetHeight(g) - mark) / 2), mark, mark);
        if (selected)
        {
            using var accent = new SolidBrush(Enabled ? theme.Accent : theme.TextTertiary);
            g.FillEllipse(accent, markRect);
            using var check = new Pen(theme.OnAccent, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(check, new[]
            {
                new PointF(markRect.X + mark * 0.27f, markRect.Y + mark * 0.52f),
                new PointF(markRect.X + mark * 0.44f, markRect.Y + mark * 0.68f),
                new PointF(markRect.X + mark * 0.74f, markRect.Y + mark * 0.35f)
            });
        }
        else
        {
            using var ring = new Pen(secondary, 1.5f * s);
            g.DrawEllipse(ring, RectangleF.Inflate(markRect, -0.75f * s, -0.75f * s));
        }

        Draw.WrappedText(g, Text, titleFont, titleRect, text);
        Draw.WrappedText(g, description, bodyFont, descRect, secondary);
        if (status.Length > 0)
        {
            float dot = 7 * s;
            Color statusColor = Enabled ? theme.StatusColor(statusKind) : theme.TextTertiary;
            using var dotBrush = new SolidBrush(statusColor);
            g.FillEllipse(dotBrush, pad, statusRect.Y + (bodyFont.GetHeight(g) - dot) / 2, dot, dot);
            Draw.WrappedText(g, status, bodyFont, statusRect, statusColor);
        }
    }
}
internal enum ButtonStyle { Primary, Secondary }

/// <summary>Flat rounded button in the Windows 11 style.</summary>
internal sealed class ModernButton : Button
{
    private Theme theme = Theme.FromSystem();
    private bool hover, pressed;

    internal ButtonStyle Kind { get; init; } = ButtonStyle.Secondary;

    internal ModernButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
    }

    internal void ApplyTheme(Theme t) { theme = t; BackColor = t.Background; Invalidate(); }

    public override Size GetPreferredSize(Size proposedSize)
    {
        using var graphics = CreateGraphics();
        using var font = Kind == ButtonStyle.Primary ? Fonts.Strong() : Fonts.Body();
        var text = TextRenderer.MeasureText(graphics, Text, font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        return new Size(text.Width + LogicalToDeviceUnits(30), LogicalToDeviceUnits(40));
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Draw.Smooth(g);
        g.Clear(theme.Background);
        float s = DeviceDpi / 96f;
        var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color fill, border, text;
        if (Kind == ButtonStyle.Primary)
        {
            fill = !Enabled ? Theme.Mix(theme.Background, theme.TextTertiary, 0.35)
                 : pressed ? Theme.Mix(theme.Accent, theme.Background, 0.25)
                 : hover ? Theme.Mix(theme.Accent, theme.Background, 0.12) : theme.Accent;
            border = fill;
            text = Enabled ? theme.OnAccent : theme.Background;
        }
        else
        {
            fill = !Enabled || pressed ? theme.Background : hover ? theme.SurfaceHover : theme.Surface;
            border = theme.Border;
            text = Enabled ? (pressed ? theme.TextSecondary : theme.Text) : theme.TextTertiary;
        }
        using (var path = Draw.Rounded(box, 5 * s))
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
            using var pen = new Pen(border, 1f);
            g.DrawPath(pen, path);
        }
        if (Focused && ShowFocusCues)
        {
            using var path = Draw.Rounded(RectangleF.Inflate(box, -3 * s, -3 * s), 3 * s);
            using var pen = new Pen(text, 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, path);
        }
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        using var font = Kind == ButtonStyle.Primary ? Fonts.Strong() : Fonts.Body();
        TextRenderer.DrawText(g, Text, font, ClientRectangle, text, flags | TextFormatFlags.NoPrefix);
    }
}
/// <summary>Small indeterminate progress ring shown while an operation is running.</summary>
internal sealed class Spinner : Control
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 16 };
    private Theme theme = Theme.FromSystem();
    private float angle;

    internal Spinner()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        timer.Tick += (_, _) => { angle = (angle + 6) % 360; Invalidate(); };
        Visible = false;
    }

    internal bool Spinning
    {
        get => timer.Enabled;
        set { timer.Enabled = value; Visible = value; }
    }

    internal void ApplyTheme(Theme t) { theme = t; BackColor = t.Background; Invalidate(); }

    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Draw.Smooth(g);
        g.Clear(theme.Background);
        float s = DeviceDpi / 96f, w = 2f * s;
        var r = new RectangleF(w, w, Width - w * 2 - 1, Height - w * 2 - 1);
        using var pen = new Pen(theme.Accent, w) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, r, angle, 100);
    }
}
