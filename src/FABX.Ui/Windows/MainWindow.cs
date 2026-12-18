using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// The main window, like the home screen of an antivirus: a green header with the state of the protection, four cards (decoys,
    /// real files, internet, freezing) and the latest alerts. It shows what <see cref="SetData"/> gives it (see
    /// <see cref="DashboardView"/>) and raises <c>Chosen</c> with a <see cref="DashboardActions"/> id; it never talks to the service.
    /// Everything is drawn with GDI+ (no image files) and updated in place: no control is created after the constructor.
    /// </summary>
    public sealed class MainWindow : ThemedForm
    {
        private readonly List<Font> _fonts = new();
        private readonly Look _look;
        private readonly HeaderPanel _header;
        private readonly CardPanel[] _cards = new CardPanel[4];
        private readonly RecentPanel _recent;
        private readonly Label _footer;
        private readonly Icon _icon;

        protected override bool EscapeCloses => true;

        public MainWindow(Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = Caption;
            ShowIcon = true;
            ShowInTaskbar = true;
            _icon = TrayIcons.Create(TrayIconState.Normal, 32);
            Icon = _icon;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 600);
            MinimumSize = new Size(720, 560);

            _look = new Look(Colors, Font)
            {
                Title = NewFont("Segoe UI Semibold", 20f),
                Headline = NewFont("Segoe UI Semibold", 13f),
                HeaderDetail = NewFont("Segoe UI", 9.75f),
                HeaderButton = NewFont("Segoe UI Semibold", 9.75f),
                CardTitle = NewFont("Segoe UI Semibold", 10f),
                Value = NewFont("Segoe UI Semibold", 15f),
                Small = NewFont("Segoe UI", 9f),
                Chip = NewFont("Segoe UI Semibold", 8.25f),
            };

            _header = new HeaderPanel(_look, ChooseAction) { Dock = DockStyle.Top, Height = 152, TabIndex = 0 };

            var body = new Panel { Dock = DockStyle.Fill, BackColor = Colors.Back, Padding = new Padding(11), TabIndex = 1 };
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 232,
                ColumnCount = 2,
                RowCount = 2,
                BackColor = Colors.Back,
                Margin = new Padding(0),
                TabIndex = 0,
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            for (var i = 0; i < _cards.Length; i++)
            {
                var link = MakeLink("", () => { });
                var card = new CardPanel(_look, link, ChooseAction) { Dock = DockStyle.Fill, Margin = new Padding(5), TabIndex = i };
                _cards[i] = card;
                grid.Controls.Add(card, i % 2, i / 2);
            }

            var history = MakeLink(T.MenuHistory, () => Choose(DashboardActions.History));
            _recent = new RecentPanel(_look, T.RecentTitle, T.RecentEmpty, history) { Dock = DockStyle.Fill, Margin = new Padding(5), TabIndex = 1 };
            var recentHost = new Panel { Dock = DockStyle.Fill, BackColor = Colors.Back, Padding = new Padding(5), TabIndex = 1 };
            recentHost.Controls.Add(_recent);
            body.Controls.Add(recentHost);
            body.Controls.Add(grid);

            _footer = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 32,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Colors.Muted,
                BackColor = Colors.Back,
                Padding = new Padding(16, 0, 0, 0),
                UseMnemonic = false,
                TabStop = false,
            };

            Controls.Add(body);
            Controls.Add(_footer);
            Controls.Add(_header);

            SetData(DashboardView.From(null, false, T.NotRunning, T, DateTime.UtcNow, ""));
        }

        private Font NewFont(string family, float points)
        {
            var font = new Font(family, points, FontStyle.Regular, GraphicsUnit.Point);
            _fonts.Add(font);
            return font;
        }

        private void ChooseAction(string? id)
        {
            if (!string.IsNullOrEmpty(id)) Choose(id!);
        }

        /// <summary>Shows this state in place: nothing is created again, only text, colours and what is drawn change.</summary>
        public void SetData(DashboardView view)
        {
            SuspendLayout();
            try
            {
                _header.SetData(view);
                for (var i = 0; i < _cards.Length; i++) _cards[i].SetData(view.Cards[i]);
                _recent.SetData(view.Recent);
                _footer.Text = view.Footer;
            }
            finally { ResumeLayout(true); }
            Invalidate(true);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            foreach (var font in _fonts) font.Dispose();
            _fonts.Clear();
            _icon.Dispose();
        }

        // ---- drawing helpers ----

        /// <summary>The theme and the fonts the parts of the window share (the window owns and disposes the fonts).</summary>
        private sealed class Look
        {
            public Look(Theme theme, Font regular) { Theme = theme; Regular = regular; }
            public Theme Theme { get; }
            public Font Regular { get; }
            public Font Title { get; init; } = null!;
            public Font Headline { get; init; } = null!;
            public Font HeaderDetail { get; init; } = null!;
            public Font HeaderButton { get; init; } = null!;
            public Font CardTitle { get; init; } = null!;
            public Font Value { get; init; } = null!;
            public Font Small { get; init; } = null!;
            public Font Chip { get; init; } = null!;
        }

        private static int Px(Control c, float logical) => (int)Math.Round(logical * c.DeviceDpi / 96f);

        private static Color Blend(Color top, Color bottom, double amount) => Color.FromArgb(
            (int)Math.Round(top.R * amount + bottom.R * (1 - amount)),
            (int)Math.Round(top.G * amount + bottom.G * (1 - amount)),
            (int)Math.Round(top.B * amount + bottom.B * (1 - amount)));

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var d = Math.Max(2, radius * 2);
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private const TextFormatFlags Plain = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top;

        private static void DrawText(Graphics g, string text, Font font, Rectangle rect, Color color, TextFormatFlags extra = 0) =>
            TextRenderer.DrawText(g, text, font, rect, color, Plain | extra);

        private static Size Measure(Graphics g, string text, Font font) =>
            TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), Plain);

        // ---- header ----

        private sealed class HeaderPanel : Panel
        {
            private readonly Look _look;
            private readonly Action<string?> _choose;
            private readonly Label _title;
            private readonly Label _headline;
            private readonly Label _detail;
            private readonly Button _action;
            private DashboardLevel _level = DashboardLevel.Offline;
            private string? _actionId;
            private bool _hasAction;   // not _action.Visible: that is false while the window is not shown yet
            private Bitmap? _logo;

            public HeaderPanel(Look look, Action<string?> choose)
            {
                _look = look;
                _choose = choose;
                DoubleBuffered = true;
                ResizeRedraw = true;
                var theme = look.Theme;
                Label Make(Font font, Color color) => new()
                {
                    AutoSize = true,
                    Font = font,
                    ForeColor = color,
                    BackColor = Color.Transparent,
                    UseMnemonic = false,
                };
                _title = Make(look.Title, theme.HeaderFore);
                _headline = Make(look.Headline, theme.HeaderFore);
                _detail = Make(look.HeaderDetail, Blend(theme.HeaderFore, Blend(theme.Header, theme.HeaderEnd, 0.5), 0.88));
                _title.Text = ThemedForm.Caption;
                _action = new Button
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false,
                    BackColor = Color.White,
                    ForeColor = theme.Header,
                    Font = look.HeaderButton,
                    Padding = new Padding(12, 2, 12, 2),
                    UseMnemonic = false,
                    Visible = false,
                    TabIndex = 0,
                };
                _action.FlatAppearance.BorderColor = Color.White;
                _action.FlatAppearance.MouseOverBackColor = Blend(Color.White, theme.HeaderEnd, 0.88);
                _action.FlatAppearance.MouseDownBackColor = Blend(Color.White, theme.HeaderEnd, 0.78);
                _action.Click += (_, _) => _choose(_actionId);
                Controls.Add(_title);
                Controls.Add(_headline);
                Controls.Add(_detail);
                Controls.Add(_action);
            }

            public void SetData(DashboardView view)
            {
                _level = view.Level;
                _actionId = view.ActionId;
                ApplyLevelColours();
                _headline.Text = view.Headline;
                _detail.Text = view.Detail;
                _action.Text = view.ActionText ?? "";
                _hasAction = view.ActionText != null;
                _action.Visible = _hasAction;
                AccessibleName = ThemedForm.Caption + ": " + view.Headline + ". " + view.Detail;
                DoLayout();
                Invalidate();
            }

            /// <summary>The header's gradient for the level: green when protected, amber when something needs the user, grey when the service is away.</summary>
            private (Color Start, Color End) LevelColours => HeaderColours(_look.Theme, _level);

            private void ApplyLevelColours()
            {
                var (start, end) = LevelColours;
                _detail.ForeColor = Blend(_look.Theme.HeaderFore, Blend(start, end, 0.5), 0.88);
                _action.ForeColor = start;
                _action.FlatAppearance.MouseOverBackColor = Blend(Color.White, end, 0.88);
                _action.FlatAppearance.MouseDownBackColor = Blend(Color.White, end, 0.78);
            }

            private Rectangle LogoRect => new(Px(this, 24), (Height - Px(this, 56)) / 2, Px(this, 56), Px(this, 56));
            private Rectangle GlyphRect => new(Width - Px(this, 24) - Px(this, 64), (Height - Px(this, 64)) / 2, Px(this, 64), Px(this, 64));

            protected override void OnResize(EventArgs eventargs)
            {
                base.OnResize(eventargs);
                DoLayout();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                DoLayout();
            }

            private void DoLayout()
            {
                if (_title == null || _action == null || Width <= 0) return;
                var left = LogoRect.Right + Px(this, 16);
                var available = Math.Max(Px(this, 120), GlyphRect.Left - Px(this, 16) - left);
                _headline.MaximumSize = new Size(available, 0);
                _detail.MaximumSize = new Size(available, 0);
                var gap = Px(this, 2);
                var buttonGap = Px(this, 10);
                var block = _title.PreferredSize.Height + _headline.PreferredSize.Height + gap + _detail.PreferredSize.Height
                    + (_hasAction ? buttonGap + _action.PreferredSize.Height : 0);
                var y = Math.Max(Px(this, 4), (Height - block) / 2);
                _title.Location = new Point(left, y);
                y += _title.PreferredSize.Height;
                _headline.Location = new Point(left, y);
                y += _headline.PreferredSize.Height + gap;
                _detail.Location = new Point(left, y);
                y += _detail.PreferredSize.Height + buttonGap;
                _action.Location = new Point(left, y);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var theme = _look.Theme;
                if (ClientRectangle.Width <= 0 || ClientRectangle.Height <= 0) return;
                var (start, end) = HeaderColours(theme, _level);
                using var brush = new LinearGradientBrush(ClientRectangle, start, end, LinearGradientMode.Horizontal);
                e.Graphics.FillRectangle(brush, ClientRectangle);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var logo = LogoRect;
                if (_logo == null || _logo.Width != logo.Width)
                {
                    _logo?.Dispose();
                    _logo = TrayIcons.DrawLogo(logo.Width, inverted: true);
                }
                g.DrawImage(_logo, logo);
                DrawStatusGlyph(g, GlyphRect, _level, _look.Theme);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _logo?.Dispose();
                base.Dispose(disposing);
            }
        }

        internal static (Color Start, Color End) HeaderColours(Theme theme, DashboardLevel level) => level switch
        {
            DashboardLevel.Attention => (theme.HeaderWarn, theme.HeaderWarnEnd),
            DashboardLevel.Offline => (theme.HeaderOff, theme.HeaderOffEnd),
            _ => (theme.Header, theme.HeaderEnd),
        };

        private static void DrawStatusGlyph(Graphics g, Rectangle r, DashboardLevel level, Theme theme)
        {
            float x = r.X, y = r.Y, s = r.Width;
            PointF P(float fx, float fy) => new(x + s * fx, y + s * fy);
            // A white disc on every header, with the mark in the header's own colour.
            var fill = Color.White;
            var mark = HeaderColours(theme, level).Start;
            using (var back = new SolidBrush(fill)) g.FillEllipse(back, r);
            using var pen = new Pen(mark, s * (level == DashboardLevel.Attention ? 0.10f : 0.09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            switch (level)
            {
                case DashboardLevel.Attention:
                    g.DrawLine(pen, P(0.5f, 0.24f), P(0.5f, 0.56f));
                    using (var dot = new SolidBrush(mark)) g.FillEllipse(dot, x + s * 0.5f - s * 0.065f, y + s * 0.70f - s * 0.065f, s * 0.13f, s * 0.13f);
                    break;
                case DashboardLevel.Offline:
                    g.DrawLine(pen, P(0.30f, 0.5f), P(0.70f, 0.5f));
                    break;
                default:
                    g.DrawLines(pen, new[] { P(0.28f, 0.52f), P(0.43f, 0.67f), P(0.72f, 0.35f) });
                    break;
            }
        }

        // ---- cards ----

        private sealed class CardPanel : Panel
        {
            private readonly Look _look;
            private readonly LinkLabel _link;
            private readonly Action<string?> _choose;
            private DashboardCard? _card;

            public CardPanel(Look look, LinkLabel link, Action<string?> choose)
            {
                _look = look;
                _link = link;
                _choose = choose;
                DoubleBuffered = true;
                ResizeRedraw = true;
                BackColor = look.Theme.Back;
                _link.BackColor = look.Theme.Surface;
                _link.Margin = new Padding(0);
                _link.Visible = false;
                _link.LinkClicked += (_, _) => _choose(_card?.ActionId);
                Controls.Add(_link);
            }

            public void SetData(DashboardCard card)
            {
                _card = card;
                _link.Text = card.ActionText ?? "";
                _link.Visible = card.ActionText != null;
                _link.AccessibleName = card.ActionText == null ? null : card.ActionText + " " + card.Title;
                AccessibleName = $"{card.Title}: {card.Value}. {card.Detail}";
                DoLayout();
                Invalidate();
            }

            protected override void OnResize(EventArgs eventargs)
            {
                base.OnResize(eventargs);
                DoLayout();
            }

            private int Pad => Px(this, 14);

            private void DoLayout()
            {
                if (_link == null || _card == null) return;
                using var g = CreateGraphics();
                var title = Measure(g, _card.Title, _look.CardTitle).Height;
                var value = Measure(g, _card.Value, _look.Value).Height;
                _link.Location = new Point(Width - Pad - _link.PreferredSize.Width, Pad - Px(this, 2) + title + (value - _link.PreferredSize.Height) / 2);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (_card == null || Width < 20 || Height < 20) return;
                var g = e.Graphics;
                var theme = _look.Theme;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundRect(box, Px(this, 10)))
                using (var surface = new SolidBrush(theme.Surface))
                using (var border = new Pen(theme.Border, 1f))
                {
                    g.FillPath(surface, path);
                    g.DrawPath(border, path);
                }

                var pad = Pad;
                var titleSize = Measure(g, _card.Title, _look.CardTitle);
                var valueSize = Measure(g, _card.Value, _look.Value);
                var rowHeight = titleSize.Height + valueSize.Height - Px(this, 2);
                var glyph = Px(this, 32);
                var top = pad - Px(this, 2);
                var glyphRect = new Rectangle(pad, top + (rowHeight - glyph) / 2, glyph, glyph);
                using (var soft = new SolidBrush(Color.FromArgb(40, theme.Accent))) g.FillEllipse(soft, glyphRect);
                var inner = Rectangle.Inflate(glyphRect, -Px(this, 7), -Px(this, 7));
                DrawCardGlyph(g, inner, _card.Kind, theme.Accent);

                var textLeft = glyphRect.Right + Px(this, 10);
                var chipRect = DrawChip(g, _card.Chip, _card.ChipTone, top);
                DrawText(g, _card.Title, _look.CardTitle, new Rectangle(textLeft, top, Math.Max(10, chipRect.Left - textLeft - Px(this, 6)), titleSize.Height), theme.Fore, TextFormatFlags.EndEllipsis);
                var valueWidth = Width - pad - textLeft - (_card.ActionText != null ? _link.PreferredSize.Width + Px(this, 8) : 0);
                DrawText(g, _card.Value, _look.Value, new Rectangle(textLeft, top + titleSize.Height - Px(this, 2), Math.Max(10, valueWidth), valueSize.Height), theme.Fore, TextFormatFlags.EndEllipsis);

                var detailTop = top + rowHeight + Px(this, 8);
                var detailRect = new Rectangle(pad, detailTop, Width - 2 * pad, Math.Max(10, Height - detailTop - pad + Px(this, 4)));
                DrawText(g, _card.Detail, _look.Small, detailRect, theme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
            }

            private Rectangle DrawChip(Graphics g, string text, ChipTone tone, int top)
            {
                var theme = _look.Theme;
                var color = tone == ChipTone.Good ? theme.Good : tone == ChipTone.Warn ? theme.Warn : theme.Muted;
                var size = Measure(g, text, _look.Chip);
                var w = size.Width + Px(this, 16);
                var h = size.Height + Px(this, 4);
                var rect = new Rectangle(Width - Pad - w, top, w, h);
                using (var path = RoundRect(rect, h / 2))
                using (var back = new SolidBrush(Color.FromArgb(46, color)))
                    g.FillPath(back, path);
                DrawText(g, text, _look.Chip, new Rectangle(rect.X, rect.Y + (h - size.Height) / 2, w, size.Height), color, TextFormatFlags.HorizontalCenter);
                return rect;
            }
        }

        private static void DrawCardGlyph(Graphics g, Rectangle r, DashboardCardKind kind, Color color)
        {
            float x = r.X, y = r.Y, s = Math.Min(r.Width, r.Height);
            var cx = x + s / 2; var cy = y + s / 2;
            using var pen = new Pen(color, Math.Max(1.4f, s / 11f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            switch (kind)
            {
                case DashboardCardKind.Decoys:
                    g.DrawEllipse(pen, x, y, s, s);
                    g.DrawEllipse(pen, cx - s * 0.30f, cy - s * 0.30f, s * 0.60f, s * 0.60f);
                    using (var dot = new SolidBrush(color)) g.FillEllipse(dot, cx - s * 0.11f, cy - s * 0.11f, s * 0.22f, s * 0.22f);
                    break;
                case DashboardCardKind.RealFiles:
                {
                    var w = s * 0.74f; var left = cx - w / 2; var fold = s * 0.28f;
                    g.DrawPolygon(pen, new[]
                    {
                        new PointF(left, y), new PointF(left + w - fold, y), new PointF(left + w, y + fold),
                        new PointF(left + w, y + s), new PointF(left, y + s),
                    });
                    g.DrawLines(pen, new[] { new PointF(left + w - fold, y), new PointF(left + w - fold, y + fold), new PointF(left + w, y + fold) });
                    g.DrawLine(pen, left + w * 0.22f, y + s * 0.62f, left + w * 0.78f, y + s * 0.62f);
                    g.DrawLine(pen, left + w * 0.22f, y + s * 0.82f, left + w * 0.62f, y + s * 0.82f);
                    break;
                }
                case DashboardCardKind.Browsers:
                {
                    // A browser window: a rounded rectangle, a top bar and three dots in it.
                    var h = s * 0.82f; var top = cy - h / 2; var bar = top + h * 0.30f;
                    using (var path = RoundRect(new Rectangle((int)Math.Round(x), (int)Math.Round(top), (int)Math.Round(s), (int)Math.Round(h)), Math.Max(2, (int)(s * 0.16f))))
                        g.DrawPath(pen, path);
                    g.DrawLine(pen, x, bar, x + s, bar);
                    using var dot = new SolidBrush(color);
                    var d = Math.Max(1.6f, s * 0.11f);
                    for (var k = 0; k < 3; k++) g.FillEllipse(dot, x + s * 0.16f + k * s * 0.17f - d / 2, top + (bar - top) / 2 - d / 2, d, d);
                    break;
                }
                default:
                    for (var k = 0; k < 3; k++)
                    {
                        var angle = Math.PI / 3 * k;
                        var dx = (float)Math.Cos(angle) * s / 2; var dy = (float)Math.Sin(angle) * s / 2;
                        g.DrawLine(pen, cx - dx, cy - dy, cx + dx, cy + dy);
                        // A small tick near each end, across the arm.
                        var tx = -(float)Math.Sin(angle) * s * 0.14f; var ty = (float)Math.Cos(angle) * s * 0.14f;
                        foreach (var sign in new[] { -1f, 1f })
                        {
                            var px = cx + dx * 0.62f * sign; var py = cy + dy * 0.62f * sign;
                            g.DrawLine(pen, px - tx, py - ty, px + tx, py + ty);
                        }
                    }
                    break;
            }
        }

        // ---- recent activity ----

        private sealed class RecentPanel : Panel
        {
            private readonly Look _look;
            private readonly string _title;
            private readonly string _empty;
            private readonly LinkLabel _history;
            private IReadOnlyList<RecentRow> _rows = Array.Empty<RecentRow>();

            public RecentPanel(Look look, string title, string empty, LinkLabel history)
            {
                _look = look;
                _title = title;
                _empty = empty;
                _history = history;
                DoubleBuffered = true;
                ResizeRedraw = true;
                BackColor = look.Theme.Back;
                _history.BackColor = look.Theme.Surface;
                _history.Margin = new Padding(0);
                Controls.Add(_history);
                AccessibleName = title;
            }

            public void SetData(IReadOnlyList<RecentRow> rows)
            {
                _rows = rows;
                Invalidate();
            }

            private int Pad => Px(this, 16);

            protected override void OnResize(EventArgs eventargs)
            {
                base.OnResize(eventargs);
                _history.Location = new Point(Width - Pad - _history.PreferredSize.Width, Height - Px(this, 10) - _history.PreferredSize.Height);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Width < 20 || Height < 20) return;
                var g = e.Graphics;
                var theme = _look.Theme;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundRect(box, Px(this, 10)))
                using (var surface = new SolidBrush(theme.Surface))
                using (var border = new Pen(theme.Border, 1f))
                {
                    g.FillPath(surface, path);
                    g.DrawPath(border, path);
                }

                var pad = Pad;
                var headingHeight = Measure(g, _title, _look.CardTitle).Height;
                DrawText(g, _title, _look.CardTitle, new Rectangle(pad, Px(this, 12), Width - 2 * pad, headingHeight), theme.Fore, TextFormatFlags.EndEllipsis);

                var rowHeight = Px(this, 22);
                var top = Px(this, 12) + headingHeight + Px(this, 6);
                var bottom = _history.Top - Px(this, 4);
                if (_rows.Count == 0)
                {
                    DrawText(g, _empty, _look.Small, new Rectangle(pad, top + Px(this, 2), Width - 2 * pad, rowHeight), theme.Muted, TextFormatFlags.EndEllipsis);
                    return;
                }
                var timeWidth = 0;
                foreach (var row in _rows) timeWidth = Math.Max(timeWidth, Measure(g, row.TimeText, _look.Small).Width);
                timeWidth += Px(this, 14);
                using var line = new Pen(Color.FromArgb(70, theme.Border), 1f);
                for (var i = 0; i < _rows.Count && top + rowHeight <= bottom; i++, top += rowHeight)
                {
                    var textHeight = Measure(g, _rows[i].Text, _look.Small).Height;
                    var y = top + (rowHeight - textHeight) / 2;
                    DrawText(g, _rows[i].TimeText, _look.Small, new Rectangle(pad, y, timeWidth, textHeight), theme.Muted);
                    DrawText(g, _rows[i].Text, _look.Small, new Rectangle(pad + timeWidth, y, Width - 2 * pad - timeWidth, textHeight), theme.Fore, TextFormatFlags.EndEllipsis);
                    if (i + 1 < _rows.Count && top + rowHeight * 2 <= bottom) g.DrawLine(line, pad, top + rowHeight, Width - pad, top + rowHeight);
                }
            }
        }
    }
}
