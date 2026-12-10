using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PeakVersusInstaller;

// Colours and fonts of the launcher: a dusk on the mountain, warm orange for the action, a blue for the rival team.
internal static class Theme
{
    public static readonly Color Back = Color.FromArgb(20, 25, 38);
    public static readonly Color Card = Color.FromArgb(31, 38, 56);
    public static readonly Color CardEdge = Color.FromArgb(50, 60, 86);
    public static readonly Color CardHover = Color.FromArgb(43, 52, 76);
    public static readonly Color Text = Color.FromArgb(244, 236, 222);
    public static readonly Color Muted = Color.FromArgb(150, 160, 182);
    public static readonly Color Accent = Color.FromArgb(236, 118, 42);
    public static readonly Color AccentHover = Color.FromArgb(250, 142, 66);
    public static readonly Color Blue = Color.FromArgb(84, 152, 236);
    public static readonly Color Good = Color.FromArgb(123, 201, 111);
    public static readonly Color Warn = Color.FromArgb(242, 193, 78);
    public static readonly Color Bad = Color.FromArgb(226, 93, 93);
    public static readonly Font Body = new("Segoe UI", 9.75f);
    public static readonly Font Bold = new("Segoe UI Semibold", 9.75f);
    public static readonly Font Small = new("Segoe UI Semibold", 8.25f);
    public static readonly Font Title = new("Segoe UI Black", 32f, FontStyle.Bold);
    public static readonly Font Subtitle = new("Segoe UI Semibold", 12f);
    public static readonly Font Section = new("Segoe UI Semibold", 12f);
    public static readonly Font Play = new("Segoe UI Black", 24f, FontStyle.Bold);
    public static readonly Font Caption = new("Segoe UI Semibold", 9.75f, FontStyle.Italic);

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        GraphicsPath path = new();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    // Dark scrollbars on Windows 10 1903 and later: the app asks for dark mode (uxtheme ordinal 135, the API
    // Explorer itself uses), then each scrolling control takes the dark Explorer theme. Older Windows keeps the
    // light scrollbars.
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd, string appName, string? idList);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    static extern int SetPreferredAppMode(int mode);

    public static void PreferDarkMode()
    {
        try
        {
            SetPreferredAppMode(2); // ForceDark; on Windows 10 1809 the same ordinal only allows dark mode, which is harmless
        }
        catch { /* not available: light scrollbars */ }
    }

    [DllImport("uxtheme.dll", EntryPoint = "#133")]
    static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    public static void DarkScrollbars(Control control)
    {
        void Apply()
        {
            try
            {
                AllowDarkModeForWindow(control.Handle, true);
                SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
                SendMessage(control.Handle, 0x031A, IntPtr.Zero, IntPtr.Zero); // WM_THEMECHANGED
            }
            catch { /* light scrollbars */ }
        }
        if (control.IsHandleCreated) { Apply(); } else { control.HandleCreated += (_, _) => Apply(); }
    }

    public static Image? Embedded(string name)
    {
        try
        {
            using Stream? stream = typeof(Theme).Assembly.GetManifestResourceStream(name);
            if (stream == null) { return null; }
            using Image image = Image.FromStream(stream);
            return new Bitmap(image); // a copy that no longer needs the stream
        }
        catch
        {
            return null;
        }
    }
}

// A panel with rounded corners and a thin edge.
internal sealed class RoundCard : Panel
{
    public RoundCard()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Card;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using GraphicsPath path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12f);
        using SolidBrush fill = new(Theme.Card);
        g.FillPath(fill, path);
        using Pen pen = new(Theme.CardEdge);
        g.DrawPath(pen, path);
    }
}

// A panel painted by its owner (the header), without flicker.
internal sealed class Canvas : Panel
{
    public Canvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
}

// A rounded button: a title, an optional caption under it, and an optional round portrait on the left.
internal sealed class PillButton : Control
{
    Color baseColor = Theme.Accent, hoverColor = Theme.AccentHover, ink = Color.White;
    Color edge = Color.Empty;
    string caption = "";
    Image? avatar;
    Bitmap? scaledAvatar;
    bool hover, pressed;

    public int Radius { get; set; } = 14;
    public bool Gradient { get; set; }
    public Font CaptionFont { get; set; } = Theme.Caption;
    public string Caption { get => caption; set { caption = value ?? ""; Invalidate(); } }
    public Color Edge { get => edge; set { edge = value; Invalidate(); } }
    public Image? Avatar { get => avatar; set { avatar = value; scaledAvatar?.Dispose(); scaledAvatar = null; Invalidate(); } }

    public PillButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        Cursor = Cursors.Hand;
        Font = Theme.Bold;
    }

    public void Colors(Color baseColor, Color hover, Color ink)
    {
        this.baseColor = baseColor;
        hoverColor = hover;
        this.ink = ink;
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool lit = hover && Enabled;
        RectangleF r = new(0.5f, pressed ? 2f : 0.5f, Width - 1.5f, Height - 2.5f);
        Color fill = !Enabled ? Color.FromArgb(56, 64, 84) : lit ? hoverColor : baseColor;
        using (GraphicsPath path = Theme.Rounded(r, Radius))
        {
            if (Gradient && Enabled)
            {
                using LinearGradientBrush brush = new(r, Theme.Mix(fill, Color.White, 0.14f), Theme.Mix(fill, Color.Black, 0.16f), LinearGradientMode.Vertical);
                g.FillPath(brush, path);
            }
            else
            {
                using SolidBrush brush = new(fill);
                g.FillPath(brush, path);
            }
            if (edge != Color.Empty)
            {
                using Pen pen = new(lit ? Theme.Muted : edge);
                g.DrawPath(pen, path);
            }
        }

        float left = r.X + 10f;
        float right = r.Right - 10f;
        if (avatar != null)
        {
            int size = (int)(r.Height - 26f);
            float x = r.X + 18f;
            DrawAvatar(g, x, r.Y + (r.Height - size) / 2f, size, lit);
            left = x + size + 6f;
            right = r.Right - 18f;
        }

        Color text = Enabled ? ink : Color.FromArgb(150, 158, 176);
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        Size title = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
        Size sub = caption.Length > 0 ? TextRenderer.MeasureText(g, caption, CaptionFont, Size.Empty, TextFormatFlags.NoPadding) : Size.Empty;
        int total = title.Height + (caption.Length > 0 ? sub.Height + 2 : 0);
        int top = (int)(r.Y + (r.Height - total) / 2f);
        Rectangle area = new((int)left, top, (int)(right - left), title.Height);
        TextRenderer.DrawText(g, Text, Font, area, text, flags);
        if (caption.Length > 0)
        {
            Rectangle capArea = new((int)left, top + title.Height + 2, (int)(right - left), sub.Height);
            TextRenderer.DrawText(g, caption, CaptionFont, capArea, Theme.Mix(text, fill, 0.22f), flags);
        }
    }

    // The portrait, in a ring; it leans and grows a little when the mouse is over the button.
    void DrawAvatar(Graphics g, float x, float y, int size, bool lit)
    {
        if (avatar == null || size <= 4) { return; }
        if (scaledAvatar == null || scaledAvatar.Width != size)
        {
            scaledAvatar?.Dispose();
            scaledAvatar = new Bitmap(size, size);
            using Graphics sg = Graphics.FromImage(scaledAvatar);
            sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            sg.DrawImage(avatar, 0, 0, size, size);
        }
        GraphicsState saved = g.Save();
        g.TranslateTransform(x + size / 2f, y + size / 2f);
        if (lit)
        {
            g.RotateTransform(-9f);
            g.ScaleTransform(1.07f, 1.07f);
        }
        RectangleF circle = new(-size / 2f, -size / 2f, size, size);
        using (SolidBrush shadow = new(Color.FromArgb(70, 0, 0, 0))) { g.FillEllipse(shadow, RectangleF.Inflate(new RectangleF(circle.X + 1.5f, circle.Y + 3f, circle.Width, circle.Height), 3f, 3f)); }
        using (SolidBrush ring = new(lit ? Theme.Warn : Color.FromArgb(250, 244, 232))) { g.FillEllipse(ring, RectangleF.Inflate(circle, 3.5f, 3.5f)); }
        using (TextureBrush picture = new(scaledAvatar, WrapMode.Clamp))
        {
            picture.TranslateTransform(-size / 2f, -size / 2f);
            g.FillEllipse(picture, circle);
        }
        g.Restore(saved);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { scaledAvatar?.Dispose(); }
        base.Dispose(disposing);
    }
}

// An on/off switch with its label, in place of a checkbox.
internal sealed class ToggleSwitch : Control
{
    bool on, hover;
    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => on;
        set
        {
            if (on == value) { return; }
            on = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        Cursor = Cursors.Hand;
        Font = Theme.Bold;
        ForeColor = Theme.Text;
        Height = 26;
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (Enabled) { Checked = !Checked; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF track = new(1f, (Height - 20) / 2f, 38f, 20f);
        Color fill = on ? (hover && Enabled ? Theme.AccentHover : Theme.Accent) : (hover && Enabled ? Color.FromArgb(86, 96, 122) : Color.FromArgb(68, 78, 102));
        if (!Enabled) { fill = Theme.Mix(fill, Parent?.BackColor ?? Theme.Back, 0.55f); }
        using (GraphicsPath path = Theme.Rounded(track, 10f))
        using (SolidBrush brush = new(fill))
        {
            g.FillPath(brush, path);
        }
        float knobX = on ? track.Right - 18f : track.X + 2f;
        using (SolidBrush knob = new(Enabled ? Color.White : Color.FromArgb(170, 176, 190))) { g.FillEllipse(knob, knobX, track.Y + 2f, 16f, 16f); }
        Rectangle label = new(48, 0, Width - 48, Height);
        TextRenderer.DrawText(g, Text, Font, label, Enabled ? ForeColor : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

// A thin rounded progress bar.
internal sealed class ProgressStrip : Control
{
    double value;
    public double Value { get => value; set { this.value = Math.Max(0, Math.Min(1, value)); Invalidate(); } }

    public ProgressStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = Height / 2f;
        using (GraphicsPath track = Theme.Rounded(new RectangleF(0, 0, Width - 1, Height - 1), radius))
        using (SolidBrush back = new(Theme.CardEdge))
        {
            g.FillPath(back, track);
        }
        if (value <= 0) { return; }
        float w = Math.Max(Height, (float)((Width - 1) * value));
        using GraphicsPath done = Theme.Rounded(new RectangleF(0, 0, w, Height - 1), radius);
        using SolidBrush fill = new(Theme.Accent);
        g.FillPath(fill, done);
    }
}

internal sealed class Dot : Control
{
    Color color = Theme.Muted;
    public Color Color { get => color; set { color = value; Invalidate(); } }

    public Dot()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(12, 12);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Card);
        using SolidBrush halo = new(Color.FromArgb(60, color));
        e.Graphics.FillEllipse(halo, 0, 0, Width - 1, Height - 1);
        using SolidBrush brush = new(color);
        e.Graphics.FillEllipse(brush, 2.5f, 2.5f, Width - 6f, Height - 6f);
    }
}
