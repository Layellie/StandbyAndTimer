using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace StandbyAndTimer.Services.Tray;

// Renders the WinForms ContextMenuStrip in one of our palettes (dark or
// light, following the app theme). The default ProfessionalRenderer ignores
// BackColor/ForeColor on the menu and uses a stock Office-style grey theme,
// which clashes with the app's UI; this subclass overrides the color table,
// paints rounded hover pills and active-state accent dots, and draws text
// with our foreground.
internal sealed class TrayMenuRenderer : WinForms.ToolStripProfessionalRenderer
{
    private readonly TrayMenuPalette _palette;

    public TrayMenuRenderer(TrayMenuPalette palette) : base(new TrayColorTable(palette))
    {
        _palette     = palette;
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _palette.AppFg : _palette.DisabledFg;
        base.OnRenderItemText(e);
    }

    // Hover / press fill painted here as a smooth rounded pill instead of by
    // the base renderer (no comctl32 v6 manifest → stock renderer ignores the
    // color table and paints SystemColors.Highlight). Active-state accent dots
    // are painted here too because OnRenderItemText clips to e.TextRectangle.
    protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
    {
        // ToolStripMenuItem.Width can exceed the drop-down's visible width
        // (extra shortcut/arrow slot), so clamp drawing to the actual visible
        // menu width so right-side rounded corners and status dots never clip.
        int visibleW = e.ToolStrip is not null
            ? Math.Min(e.Item.Width, e.ToolStrip.Width - e.Item.Bounds.Left)
            : e.Item.Width;

        var prev = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        if (e.Item.Enabled && (e.Item.Selected || e.Item.Pressed))
        {
            var bounds = new Rectangle(4, 1, Math.Max(1, visibleW - 9), Math.Max(1, e.Item.Height - 2));
            using var path = RoundedRect(bounds, 5);
            using var brush = new SolidBrush(e.Item.Pressed ? _palette.PressedBg : _palette.HoverBg);
            e.Graphics.FillPath(brush, path);
        }

        if (e.Item.Tag is true)
        {
            const float dot = 6f;
            float x = visibleW - 16f;
            float y = (e.Item.Height - dot) / 2f;
            using var dotBrush = new SolidBrush(_palette.AccentColor);
            e.Graphics.FillEllipse(dotBrush, x, y, dot, dot);
        }

        e.Graphics.SmoothingMode = prev;
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class TrayColorTable(TrayMenuPalette p) : WinForms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground       => p.SurfaceBg;
        public override Color ImageMarginGradientBegin          => p.SurfaceBg;
        public override Color ImageMarginGradientMiddle         => p.SurfaceBg;
        public override Color ImageMarginGradientEnd            => p.SurfaceBg;
        public override Color MenuBorder                        => p.BorderColor;
        // Hover = flat tint, no outline (matches the WPF HoverBg rows).
        public override Color MenuItemBorder                    => p.HoverBg;
        public override Color MenuItemSelected                  => p.HoverBg;
        public override Color MenuItemSelectedGradientBegin     => p.HoverBg;
        public override Color MenuItemSelectedGradientEnd       => p.HoverBg;
        public override Color MenuItemPressedGradientBegin      => p.PressedBg;
        public override Color MenuItemPressedGradientEnd        => p.PressedBg;
        public override Color SeparatorDark                     => p.BorderColor;
        public override Color SeparatorLight                    => p.BorderColor;
    }
}
