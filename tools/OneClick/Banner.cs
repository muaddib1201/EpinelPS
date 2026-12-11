using System.Drawing.Drawing2D;

namespace Nikke.OneClick;

/// <summary>Header drawn in code, so the repository carries no game artwork.</summary>
internal sealed class Banner : Panel
{
    internal Banner() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (SystemInformation.HighContrast || Width == 0 || Height == 0) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float h = Height, right = Width, slant = h * 0.55f;
        Slash(right - h * 2.30f, h * 0.95f, Color.FromArgb(34, 40, 49));
        Slash(right - h * 1.25f, h * 0.62f, Color.FromArgb(21, 92, 133));
        Slash(right - h * 0.55f, h * 0.16f, Color.FromArgb(120, 205, 245));
        Slash(right - h * 0.31f, h * 0.07f, Color.FromArgb(226, 61, 66));

        void Slash(float x, float width, Color color)
        {
            using var brush = new SolidBrush(color);
            g.FillPolygon(brush, [new(x + slant, 0), new(x + slant + width, 0), new(x + width, h), new PointF(x, h)]);
        }
    }
}
