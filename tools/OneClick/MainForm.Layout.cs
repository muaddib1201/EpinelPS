using System.Runtime.InteropServices;

namespace Nikke.OneClick;

internal sealed partial class MainForm
{
    private readonly Panel viewport = new() { Dock = DockStyle.Fill, AutoScroll = true, TabStop = false };
    private readonly Panel content = new();
    private readonly Banner banner = new();
    private readonly Panel footer = new() { Dock = DockStyle.Bottom };
    private readonly Panel footerRule = new() { Dock = DockStyle.Top };
    private readonly Panel statusRule = new();
    private readonly WrapLabel brand = new() { Text = "胜利女神：NIKKE", BackColor = Color.Transparent };
    private readonly WrapLabel title = new() { Text = "一键启动", BackColor = Color.Transparent };
    private readonly ServerCard local = new() { Text = "本地服", Description = "在这台电脑上玩，用本地账号登录", Selected = true, TabIndex = 0 };
    private readonly ServerCard official = new() { Text = "官服", Description = "恢复官方线路和原版客户端", TabIndex = 1 };
    private readonly WrapLabel statusHeading = new() { Text = "当前状态" };
    private readonly WrapLabel activityHeading = new() { Text = "操作进度", Visible = false };
    private readonly WrapLabel activity = new() { Visible = false };
    private readonly Spinner spinner = new();
    private readonly ModernButton refresh = new() { Text = "重新检查", TabIndex = 0 };
    private readonly ModernButton switchOnly = new() { Text = "只切换，不启动", TabIndex = 1 };
    private readonly ModernButton launch = new() { Kind = ButtonStyle.Primary, Text = "启动本地服", TabIndex = 2 };
    private readonly ToolTip tips = new();
    private readonly WrapLabel routeValue = new(), serverValue = new(), localClientValue = new(), officialClientValue = new(), uuValue = new();
    private (WrapLabel Name, WrapLabel Value)[] statusRows = [];
    private bool layingOut;

    private void InitializeLayout()
    {
        Text = Program.Title;
        StartPosition = FormStartPosition.CenterScreen;
        // All geometry is measured at the current DPI by Reflow.
        AutoScaleMode = AutoScaleMode.None;
        Font = Fonts.Body();
        ClientSize = new Size(720, 560);
        // The launcher's own icon, read from the installed client.
        try { Icon = Icon.ExtractAssociatedIcon(layout.LauncherExe); } catch (Exception e) when (e is IOException or ArgumentException) { }

        brand.Font = Fonts.Small();
        title.Font = Fonts.Title();
        foreach (var heading in new[] { statusHeading, activityHeading })
        {
            heading.Font = Fonts.Strong();
            heading.AccessibleRole = AccessibleRole.StaticText;
        }

        statusRows =
        [
            (new WrapLabel { Text = "当前线路" }, routeValue),
            (new WrapLabel { Text = "本地服" }, serverValue),
            (new WrapLabel { Text = "本地客户端" }, localClientValue),
            (new WrapLabel { Text = "官服客户端" }, officialClientValue),
            (new WrapLabel { Text = "加速器" }, uuValue)
        ];
        foreach (var (_, value) in statusRows) value.Text = "正在检查…";

        banner.Controls.AddRange([brand, title]);
        content.Controls.AddRange([banner, local, official, activityHeading, activity, spinner, statusHeading, statusRule]);
        foreach (var (name, value) in statusRows)
            content.Controls.AddRange([name, value]);
        viewport.Controls.Add(content);
        footer.Controls.AddRange([footerRule, refresh, switchOnly, launch]);
        Controls.AddRange([viewport, footer]);
        AcceptButton = launch;
        tips.SetToolTip(switchOnly, "切换到选中的服务器，但不打开启动器");

        foreach (var card in new[] { local, official }) card.ContentChanged += (_, _) => Reflow();
        viewport.SizeChanged += (_, _) => Reflow();
        launch.TextChanged += (_, _) => Reflow();
        HandleCreated += (_, _) => SetWindowLimits(initial: true);
        DpiChanged += (_, _) => BeginInvoke(() => SetWindowLimits(initial: false));
    }

    private void SetWindowLimits(bool initial)
    {
        var area = Screen.FromHandle(Handle).WorkingArea;
        MinimumSize = new Size(Math.Min(LogicalToDeviceUnits(370), area.Width),
            Math.Min(LogicalToDeviceUnits(340), area.Height));
        if (initial)
        {
            var desired = SizeFromClientSize(LogicalToDeviceUnits(new Size(720, 560)));
            Size = new Size(Math.Min(desired.Width, area.Width), Math.Min(desired.Height, area.Height));
            CenterToScreen();
        }
        Reflow();
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    private void Reflow()
    {
        if (layingOut || !IsHandleCreated || IsDisposed || Disposing || WindowState == FormWindowState.Minimized || viewport.Width == 0)
            return;

        layingOut = true;
        viewport.SuspendLayout();
        content.SuspendLayout();
        try
        {
            using var graphics = CreateGraphics();
            int pad = LogicalToDeviceUnits(22);
            int gap = LogicalToDeviceUnits(10);
            int actionHeight = LogicalToDeviceUnits(40);
            int actionRight = ClientSize.Width - pad;
            int actionY = gap;
            foreach (var button in new[] { launch, switchOnly, refresh })
            {
                int width = button.GetPreferredSize(Size.Empty).Width;
                if (actionRight - width < pad && actionRight != ClientSize.Width - pad)
                {
                    actionY += actionHeight + gap;
                    actionRight = ClientSize.Width - pad;
                }
                button.SetBounds(actionRight - width, actionY, width, actionHeight);
                actionRight -= width + gap;
            }
            footerRule.Height = LogicalToDeviceUnits(1);
            footer.Height = actionY + actionHeight + gap;

            int widthWithoutScrollbar = viewport.Width;
            int height = ArrangeContent(widthWithoutScrollbar);
            int contentWidth = widthWithoutScrollbar;
            if (height > viewport.ClientSize.Height)
            {
                contentWidth -= GetSystemMetricsForDpi(2, (uint)DeviceDpi); // SM_CXVSCROLL
                height = ArrangeContent(contentWidth);
            }
            var origin = Point.Empty;
            origin.Y = viewport.AutoScrollPosition.Y;
            content.Bounds = new Rectangle(origin, new Size(contentWidth, height));
            viewport.AutoScrollMinSize = new Size(0, height);

            int ArrangeContent(int width)
            {
                int innerWidth = Math.Max(1, width - 2 * pad);
                int y = pad;

                int inset = LogicalToDeviceUnits(18);
                int textWidth = Math.Max(1, innerWidth - 2 * inset);
                int brandBottom = Place(brand, inset, inset, textWidth);
                int bannerHeight = Place(title, inset, brandBottom + LogicalToDeviceUnits(3), textWidth) + inset;
                banner.SetBounds(pad, y, innerWidth, bannerHeight);
                y += bannerHeight + LogicalToDeviceUnits(16);

                if (innerWidth >= LogicalToDeviceUnits(540))
                {
                    int half = (innerWidth - gap) / 2;
                    int rightWidth = innerWidth - half - gap;
                    int cardHeight = Math.Max(local.MeasureHeight(graphics, half), official.MeasureHeight(graphics, rightWidth));
                    local.SetBounds(pad, y, half, cardHeight);
                    official.SetBounds(pad + half + gap, y, rightWidth, cardHeight);
                    y += cardHeight;
                }
                else
                {
                    int localHeight = local.MeasureHeight(graphics, innerWidth);
                    int officialHeight = official.MeasureHeight(graphics, innerWidth);
                    local.SetBounds(pad, y, innerWidth, localHeight);
                    official.SetBounds(pad, y + localHeight + gap, innerWidth, officialHeight);
                    y += localHeight + gap + officialHeight;
                }

                y += LogicalToDeviceUnits(20);
                if (busy || activity.Text.Length > 0)
                {
                    int spinnerSize = LogicalToDeviceUnits(16);
                    spinner.SetBounds(pad, y, spinnerSize, spinnerSize);
                    int indent = busy ? spinnerSize + gap : 0;
                    y = Place(activityHeading, pad + indent, y, Math.Max(1, innerWidth - indent)) + gap / 2;
                    y = Place(activity, pad, y, innerWidth) + LogicalToDeviceUnits(18);
                }

                y = Place(statusHeading, pad, y, innerWidth) + gap / 2;
                int lineHeight = LogicalToDeviceUnits(1);
                statusRule.SetBounds(pad, y, innerWidth, lineHeight);
                y += lineHeight + gap / 2;
                int nameWidth = LogicalToDeviceUnits(92);
                foreach (var (name, value) in statusRows)
                {
                    int nameBottom = Place(name, pad, y, nameWidth - gap);
                    int valueBottom = Place(value, pad + nameWidth, y, Math.Max(1, innerWidth - nameWidth));
                    y = Math.Max(nameBottom, valueBottom) + gap / 2;
                }
                return y + pad;
            }

            int Place(WrapLabel label, int x, int y, int width)
            {
                int height = label.MeasureHeight(graphics, width);
                label.SetBounds(x, y, width, height);
                return y + height;
            }
        }
        finally
        {
            content.ResumeLayout(false);
            viewport.ResumeLayout(true);
            layingOut = false;
        }
    }

    private void ApplyTheme()
    {
        BackColor = viewport.BackColor = content.BackColor = footer.BackColor = theme.Background;
        banner.BackColor = theme.Banner;
        banner.Invalidate(invalidateChildren: true);
        brand.ForeColor = theme.BannerCaption;
        title.ForeColor = theme.BannerText;
        statusHeading.ForeColor = activityHeading.ForeColor = theme.Text;
        activity.ForeColor = activity.Tag is StatusKind kind ? StatusForeColor(kind) : theme.TextSecondary;
        statusRule.BackColor = footerRule.BackColor = theme.Border;
        foreach (var (name, value) in statusRows)
        {
            name.ForeColor = theme.TextSecondary;
            value.ForeColor = value.Tag is StatusKind state ? StatusForeColor(state) : theme.Text;
        }
        local.ApplyTheme(theme);
        official.ApplyTheme(theme);
        spinner.ApplyTheme(theme);
        foreach (var button in new[] { refresh, switchOnly, launch }) button.ApplyTheme(theme);
    }

    private Color StatusForeColor(StatusKind kind) =>
        kind == StatusKind.Neutral ? theme.Text : theme.StatusColor(kind);

    private void SetValue(WrapLabel label, string text, StatusKind kind = StatusKind.Neutral)
    {
        if (label.Text == text && label.Tag is StatusKind current && current == kind) return;
        label.Text = text;
        label.Tag = kind;
        label.ForeColor = StatusForeColor(kind);
        Reflow();
    }

    private void SetActivity(string text, StatusKind kind = StatusKind.Neutral)
    {
        activity.Text = text;
        activityHeading.Visible = activity.Visible = text.Length > 0;
        activity.Tag = kind == StatusKind.Neutral ? null : kind;
        activity.ForeColor = kind == StatusKind.Neutral ? theme.TextSecondary : theme.StatusColor(kind);
        Reflow();
    }
}
