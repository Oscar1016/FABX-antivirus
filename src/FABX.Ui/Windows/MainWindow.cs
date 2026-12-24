using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// The main window, like the home screen of an antivirus: a green header with the state of the protection, a strip when there is a new version, four cards (decoys,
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
        private readonly TableLayoutPanel _update;   // the strip about a new version, under the header
        private readonly SpokenLabel _updateText;
        private readonly Button _updateButton;
        private UpdateView? _updateShown;            // not _update.Visible: that is false while the window is not shown yet
        private readonly Label _footer;
        private readonly Icon _icon;
        private readonly Panel _body;
        private readonly TableLayoutPanel _grid;
        private Panel _recentHost = null!;
        private Size? _minimum;   // the scaled minimum, before the screen limits it
        private Size _minimumClient;
        private bool _arranging;
        private bool _built;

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
            ClientSize = new Size(820, 676);   // room for the strip about a new version
            MinimumSize = new Size(720, 640);

            _look = new Look(() => Colors, Scaled)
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

            var body = _body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(11), TabIndex = 2 };
            var grid = _grid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 232,
                ColumnCount = 2,
                RowCount = 2,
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
                Themed(() => link.BackColor = Colors.Surface);
                var card = new CardPanel(_look, link, ChooseAction) { Dock = DockStyle.Fill, Margin = new Padding(5), TabIndex = i };
                _cards[i] = card;
                grid.Controls.Add(card, i % 2, i / 2);
            }

            var history = MakeLink(T.MenuHistory, () => Choose(DashboardActions.History));
            Themed(() => history.BackColor = Colors.Surface);
            _recent = new RecentPanel(_look, T.RecentTitle, T.RecentEmpty, history) { Dock = DockStyle.Fill, Margin = new Padding(5), TabIndex = 1 };
            var recentHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(5), TabIndex = 1 };
            _recentHost = recentHost;
            recentHost.Controls.Add(_recent);
            body.Controls.Add(recentHost);
            body.Controls.Add(grid);

            _footer = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 32,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 0, 0),
                UseMnemonic = false,
                TabStop = false,
            };

            _updateText = new SpokenLabel { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = _look.CardTitle, Margin = new Padding(0), UseMnemonic = false };
            _updateButton = MakeButton("", primary: true);
            _updateButton.Anchor = AnchorStyles.Right;
            _updateButton.Margin = new Padding(12, 0, 0, 0);
            _updateButton.Click += (_, _) => Choose(DashboardActions.Update);
            _update = new TableLayoutPanel { Dock = DockStyle.Top, Height = 48, ColumnCount = 2, RowCount = 1, Padding = new Padding(24, 6, 16, 6), Visible = false, TabIndex = 1 };
            _update.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _update.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _update.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            _update.Controls.Add(_updateText, 0, 0);
            _update.Controls.Add(_updateButton, 1, 0);

            Controls.Add(body);
            Controls.Add(_update);
            Controls.Add(_footer);
            Controls.Add(_header);
            ShowFocus(_header.Action, () => Colors.HeaderFore);
            Themed(() =>
            {
                body.BackColor = grid.BackColor = recentHost.BackColor = _footer.BackColor = Colors.Back;
                _footer.ForeColor = Colors.Muted;
                _update.BackColor = _updateText.BackColor = Colors.Surface;
                ColourUpdate();
                _header.ApplyColours();
                foreach (var card in _cards) card.ApplyColours();
                _recent.ApplyColours();
            });

            SetData(DashboardView.From(null, false, T.NotRunning, T, DateTime.UtcNow, ""));
            _built = true;
            EndBuild();
        }

        /// <summary>The usual size, never more than the screen has room for; a window smaller than its content scrolls.</summary>
        protected override void Fit()
        {
            var area = UiEnvironment.WorkingArea(this);
            var minimum = _minimum ??= MinimumSize;
            _minimumClient = minimum - SizeFromClientSize(Size.Empty);
            AutoScroll = true;
            MinimumSize = new Size(Math.Min(minimum.Width, area.Width), Math.Min(minimum.Height, area.Height));
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            PerformLayout();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            Arrange();
            base.OnLayout(levent);
        }

        /// <summary>Header, cards and footer get the height their text needs at this width.</summary>
        private void Arrange()
        {
            if (!_built || _arranging) return;
            _arranging = true;
            try
            {
                var width = Math.Max(ClientSize.Width, _minimumClient.Width - SystemInformation.VerticalScrollBarWidth);
                _header.Height = Math.Max(Scaled(152), _header.GetPreferredSize(new Size(width, 0)).Height);
                var cardWidth = (width - _body.Padding.Horizontal) / 2 - _cards[0].Margin.Horizontal;
                var card = 0;
                foreach (var c in _cards) card = Math.Max(card, c.GetPreferredSize(new Size(cardWidth, 0)).Height);
                if (_updateShown != null)
                {
                    var button = _updateShown.ActionText == null ? Size.Empty : _updateButton.GetPreferredSize(Size.Empty) + new Size(_updateButton.Margin.Horizontal, 0);
                    var text = Wrapped(_updateText.Text, _updateText.Font, width - _update.Padding.Horizontal - button.Width - Scaled(8));
                    _update.Height = Math.Max(Scaled(48), Math.Max(text, button.Height) + _update.Padding.Vertical);
                }
                _grid.Height = Math.Max(Scaled(232), 2 * (card + _cards[0].Margin.Vertical));
                _footer.Height = Math.Max(Scaled(32), TextRenderer.MeasureText(_footer.Text, Font, new Size(width - _footer.Padding.Horizontal, int.MaxValue), TextFormatFlags.WordBreak).Height);
                var recent = _recent.GetPreferredSize(new Size(width - _body.Padding.Horizontal - _recentHost.Padding.Horizontal, 0)).Height + _recentHost.Padding.Vertical;
                AutoScrollMinSize = new Size(Math.Max(0, _minimumClient.Width - SystemInformation.VerticalScrollBarWidth),
                    _header.Height + (_updateShown == null ? 0 : _update.Height) + _body.Padding.Vertical + _grid.Height + recent + _footer.Height);
            }
            finally { _arranging = false; }
        }

        private void ColourUpdate() => _updateText.ForeColor = _updateShown?.Stage == UpdateStage.Failed ? Colors.Danger : Colors.Fore;

        private Font NewFont(string family, float points)
        {
            var font = new Font(family, points * TextScale, FontStyle.Regular, GraphicsUnit.Point);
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
            var headline = _header.Headline;
            var updateStage = _updateShown?.Stage ?? UpdateStage.None;
            SuspendLayout();
            try
            {
                _header.SetData(view);
                for (var i = 0; i < _cards.Length; i++) _cards[i].SetData(view.Cards[i]);
                _recent.SetData(view.Recent);
                _footer.Text = view.Footer;
                _updateShown = view.Update;
                _updateText.Text = view.Update?.Text ?? "";
                _updateButton.Text = view.Update?.ActionText ?? "";
                _updateButton.Visible = view.Update?.ActionText != null;
                _update.Visible = view.Update != null;
                ColourUpdate();
            }
            finally { ResumeLayout(true); }
            Invalidate(true);
            if (Visible && headline != _header.Headline)
            {
                Announced.Add(AccessibleEvents.NameChange);
                _header.Notify(AccessibleEvents.NameChange);
            }
            // Said once per step, not at every percent of the download.
            if (Visible && view.Update != null && view.Update.Stage != updateStage) _updateText.Notify(AccessibleEvents.NameChange);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            foreach (var font in _fonts) font.Dispose();
            _fonts.Clear();
            _icon.Dispose();
        }

        /// <summary>A label whose changes a screen reader is told about.</summary>
        private sealed class SpokenLabel : Label
        {
            public void Notify(AccessibleEvents what) => AccessibilityNotifyClients(what, -1);
        }

        // ---- drawing helpers ----

        /// <summary>The theme and the fonts the parts of the window share (the window owns and disposes the fonts).</summary>
        private sealed class Look
        {
            private readonly Func<Theme> _theme;
            public Look(Func<Theme> theme, Func<float, int> px) { _theme = theme; Px = px; }
            public Theme Theme => _theme();
            /// <summary>A logical size in the window's pixels.</summary>
            public Func<float, int> Px { get; }
            public Font Title { get; init; } = null!;
            public Font Headline { get; init; } = null!;
            public Font HeaderDetail { get; init; } = null!;
            public Font HeaderButton { get; init; } = null!;
            public Font CardTitle { get; init; } = null!;
            public Font Value { get; init; } = null!;
            public Font Small { get; init; } = null!;
            public Font Chip { get; init; } = null!;
        }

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

        private static Size Measure(string text, Font font) =>
            TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), Plain);

        /// <summary>The height of the text wrapped at this width.</summary>
        private static int Wrapped(string text, Font font, int width) =>
            TextRenderer.MeasureText(text, font, new Size(Math.Max(10, width), int.MaxValue), Plain | TextFormatFlags.WordBreak).Height;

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
                AccessibleRole = AccessibleRole.Grouping;
                Label Make(Font font) => new()
                {
                    AutoSize = true,
                    Font = font,
                    BackColor = Color.Transparent,
                    UseMnemonic = false,
                };
                _title = Make(look.Title);
                _headline = Make(look.Headline);
                _detail = Make(look.HeaderDetail);
                _title.Text = ThemedForm.Caption;
                _action = new Button
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false,
                    Font = look.HeaderButton,
                    Padding = new Padding(12, 2, 12, 2),
                    UseMnemonic = false,
                    Visible = false,
                    TabIndex = 0,
                };
                _action.Click += (_, _) => _choose(_actionId);
                Controls.Add(_title);
                Controls.Add(_headline);
                Controls.Add(_detail);
                Controls.Add(_action);
            }

            public Button Action => _action;
            public string Headline => _headline.Text;
            public void Notify(AccessibleEvents what) => AccessibilityNotifyClients(what, -1);

            public void SetData(DashboardView view)
            {
                _level = view.Level;
                _actionId = view.ActionId;
                ApplyColours();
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

            public void ApplyColours()
            {
                var theme = _look.Theme;
                var (start, end) = LevelColours;
                _title.ForeColor = _headline.ForeColor = _detail.ForeColor = theme.HeaderFore;
                var back = theme.HeaderButtonBack;
                _action.BackColor = back;
                _action.ForeColor = theme.IsHighContrast ? theme.ButtonFore : start;
                _action.FlatAppearance.BorderColor = theme.IsHighContrast ? theme.ControlBorder : back;
                _action.FlatAppearance.MouseOverBackColor = theme.IsHighContrast ? back : Blend(back, end, 0.88);
                _action.FlatAppearance.MouseDownBackColor = theme.IsHighContrast ? back : Blend(back, end, 0.78);
                _logo?.Dispose();
                _logo = null;
                Invalidate(true);
            }

            private int Px(float logical) => _look.Px(logical);
            private Rectangle LogoRect => new(Px(24), (Height - Px(56)) / 2, Px(56), Px(56));
            private Rectangle GlyphRect => new(Width - Px(24) - Px(64), (Height - Px(64)) / 2, Px(64), Px(64));

            private int TextLeft => Px(24) + Px(56) + Px(16);

            /// <summary>The room for the text between the logo and the status mark, in a header of this width.</summary>
            private int TextWidth(int width) => Math.Max(Px(120), width - Px(24) - Px(64) - Px(16) - TextLeft);

            public override Size GetPreferredSize(Size proposedSize)
            {
                var width = proposedSize.Width > 0 ? proposedSize.Width : Width;
                return new Size(width, Block(TextWidth(width)) + 2 * Px(10));
            }

            private int Block(int available) =>
                _title.PreferredSize.Height + Wrapped(_headline.Text, _headline.Font, available) + Px(2) + Wrapped(_detail.Text, _detail.Font, available)
                + (_hasAction ? Px(10) + _action.PreferredSize.Height : 0);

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
                var left = TextLeft;
                var available = TextWidth(Width);
                _headline.MaximumSize = new Size(available, 0);
                _detail.MaximumSize = new Size(available, 0);
                var gap = Px(2);
                var buttonGap = Px(10);
                var block = _title.PreferredSize.Height + _headline.PreferredSize.Height + gap + _detail.PreferredSize.Height
                    + (_hasAction ? buttonGap + _action.PreferredSize.Height : 0);
                var y = Math.Max(Px(4), (Height - block) / 2);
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
                if (theme.IsHighContrast)
                {
                    using var flat = new SolidBrush(start);
                    e.Graphics.FillRectangle(flat, ClientRectangle);
                    using var line = new Pen(theme.Border, Px(1));
                    e.Graphics.DrawLine(line, 0, Height - 1, Width, Height - 1);
                    return;
                }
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
                    var theme = _look.Theme;
                    _logo = theme.IsHighContrast ? TrayIcons.DrawLogo(logo.Width, theme.Fore, theme.Back) : TrayIcons.DrawLogo(logo.Width, inverted: true);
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
            // A white disc on every header, with the mark in the header's own colour; in high contrast, a ring and a mark in text colour.
            var mark = theme.IsHighContrast ? theme.Fore : HeaderColours(theme, level).Start;
            if (theme.IsHighContrast)
            {
                using var ring = new Pen(theme.Fore, Math.Max(1f, s / 20f));
                g.DrawEllipse(ring, r);
            }
            else
            {
                using var back = new SolidBrush(Color.White);
                g.FillEllipse(back, r);
            }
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
                AccessibleRole = AccessibleRole.Grouping;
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
                AccessibleName = $"{card.Title}: {card.Value}. {card.Chip}. {card.Detail}";
                DoLayout();
                Invalidate();
            }

            protected override void OnResize(EventArgs eventargs)
            {
                base.OnResize(eventargs);
                DoLayout();
            }

            public void ApplyColours()
            {
                BackColor = _look.Theme.Back;
                Invalidate();
            }

            private int Px(float logical) => _look.Px(logical);
            private int Pad => Px(14);

            private Size ChipSize
            {
                get
                {
                    var text = Measure(_card!.Chip, _look.Chip);
                    return new Size(text.Width + Px(16), text.Height + Px(4));
                }
            }

            /// <summary>Where everything goes in a card of this width: title and value wrap rather than being cut.</summary>
            private (Rectangle Glyph, Rectangle Title, Rectangle Value, Rectangle Detail) Parts(int width)
            {
                var pad = Pad;
                var glyph = Px(32);
                var textLeft = pad + glyph + Px(10);
                var top = pad - Px(2);
                var titleWidth = Math.Max(10, width - pad - ChipSize.Width - Px(6) - textLeft);
                var title = Wrapped(_card!.Title, _look.CardTitle, titleWidth);
                var valueWidth = Math.Max(10, width - pad - textLeft - (_card.ActionText != null ? _link.PreferredSize.Width + Px(8) : 0));
                var value = Wrapped(_card.Value, _look.Value, valueWidth);
                var rowHeight = title + value - Px(2);
                var detailTop = top + rowHeight + Px(8);
                var detailWidth = Math.Max(10, width - 2 * pad);
                return (new Rectangle(pad, top + (rowHeight - glyph) / 2, glyph, glyph),
                    new Rectangle(textLeft, top, titleWidth, title),
                    new Rectangle(textLeft, top + title - Px(2), valueWidth, value),
                    new Rectangle(pad, detailTop, detailWidth, Wrapped(_card.Detail, _look.Small, detailWidth)));
            }

            public override Size GetPreferredSize(Size proposedSize)
            {
                var width = proposedSize.Width > 0 ? proposedSize.Width : Width;
                return new Size(width, _card == null ? 0 : Parts(width).Detail.Bottom + Pad - Px(4));
            }

            private void DoLayout()
            {
                if (_link == null || _card == null) return;
                var value = Parts(Width).Value;
                _link.Location = new Point(Width - Pad - _link.PreferredSize.Width, value.Top + (value.Height - _link.PreferredSize.Height) / 2);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (_card == null || Width < 20 || Height < 20) return;
                var g = e.Graphics;
                var theme = _look.Theme;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundRect(box, Px(10)))
                using (var surface = new SolidBrush(theme.Surface))
                using (var border = new Pen(theme.Border, 1f))
                {
                    g.FillPath(surface, path);
                    g.DrawPath(border, path);
                }

                var parts = Parts(Width);
                if (!theme.IsHighContrast)
                    using (var soft = new SolidBrush(Color.FromArgb(40, theme.Accent))) g.FillEllipse(soft, parts.Glyph);
                var inner = Rectangle.Inflate(parts.Glyph, -Px(7), -Px(7));
                DrawCardGlyph(g, inner, _card.Kind, theme.IsHighContrast ? theme.Fore : theme.Accent);

                DrawChip(g, _card.Chip, _card.ChipTone, parts.Title.Top);
                DrawText(g, _card.Title, _look.CardTitle, parts.Title, theme.Fore, TextFormatFlags.WordBreak);
                DrawText(g, _card.Value, _look.Value, parts.Value, theme.Fore, TextFormatFlags.WordBreak);
                DrawText(g, _card.Detail, _look.Small, parts.Detail, theme.Muted, TextFormatFlags.WordBreak);
            }

            private void DrawChip(Graphics g, string text, ChipTone tone, int top)
            {
                var theme = _look.Theme;
                var color = tone == ChipTone.Good ? theme.Good : tone == ChipTone.Warn ? theme.Warn : theme.Muted;
                var size = ChipSize;
                var rect = new Rectangle(Width - Pad - size.Width, top, size.Width, size.Height);
                using (var path = RoundRect(rect, size.Height / 2))
                {
                    if (theme.IsHighContrast)
                    {
                        using var outline = new Pen(color, 1f);
                        g.DrawPath(outline, path);
                    }
                    else
                    {
                        using var back = new SolidBrush(Color.FromArgb(Theme.ChipFillAlpha, color));
                        g.FillPath(back, path);
                    }
                }
                DrawText(g, text, _look.Chip, new Rectangle(rect.X, rect.Y + Px(2), rect.Width, rect.Height - Px(4)), color, TextFormatFlags.HorizontalCenter);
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
                            var ax = cx + dx * 0.62f * sign; var ay = cy + dy * 0.62f * sign;
                            g.DrawLine(pen, ax - tx, ay - ty, ax + tx, ay + ty);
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
                AccessibleRole = AccessibleRole.Grouping;
                _history.Margin = new Padding(0);
                Controls.Add(_history);
                AccessibleName = title;
            }

            public void SetData(IReadOnlyList<RecentRow> rows)
            {
                _rows = rows;
                // The rows are painted: a screen reader gets them from the name.
                AccessibleName = _title + ": " + (rows.Count == 0 ? _empty : string.Join("; ", rows.Select(r => r.TimeText + " " + r.Text)));
                Invalidate();
            }

            public void ApplyColours()
            {
                BackColor = _look.Theme.Back;
                Invalidate();
            }

            private int Px(float logical) => _look.Px(logical);
            private int Pad => Px(16);

            private int TimeWidth
            {
                get
                {
                    var width = 0;
                    foreach (var row in _rows) width = Math.Max(width, Measure(row.TimeText, _look.Small).Width);
                    return width + Px(14);
                }
            }

            private int HeadingHeight => Measure(_title, _look.CardTitle).Height;
            private int RowsTop => Px(12) + HeadingHeight + Px(6);

            private int RowHeight(RecentRow row, int textWidth) => Math.Max(Px(22), Wrapped(row.Text, _look.Small, textWidth) + Px(6));

            /// <summary>The heading, the newest alert whole (or the "nothing yet" line) and the link to the rest.</summary>
            public override Size GetPreferredSize(Size proposedSize)
            {
                var width = proposedSize.Width > 0 ? proposedSize.Width : Width;
                var rows = _rows.Count == 0
                    ? Math.Max(Px(22), Wrapped(_empty, _look.Small, width - 2 * Pad) + Px(6))
                    : RowHeight(_rows[0], width - 2 * Pad - TimeWidth);
                return new Size(width, RowsTop + rows + Px(4) + _history.PreferredSize.Height + Px(10));
            }

            protected override void OnResize(EventArgs eventargs)
            {
                base.OnResize(eventargs);
                _history.Location = new Point(Width - Pad - _history.PreferredSize.Width, Height - Px(10) - _history.PreferredSize.Height);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Width < 20 || Height < 20) return;
                var g = e.Graphics;
                var theme = _look.Theme;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundRect(box, Px(10)))
                using (var surface = new SolidBrush(theme.Surface))
                using (var border = new Pen(theme.Border, 1f))
                {
                    g.FillPath(surface, path);
                    g.DrawPath(border, path);
                }

                var pad = Pad;
                DrawText(g, _title, _look.CardTitle, new Rectangle(pad, Px(12), Width - 2 * pad, HeadingHeight), theme.Fore);

                var top = RowsTop;
                var bottom = _history.Top - Px(4);
                if (_rows.Count == 0)
                {
                    DrawText(g, _empty, _look.Small, new Rectangle(pad, top + Px(2), Width - 2 * pad, Math.Max(10, bottom - top)), theme.Muted, TextFormatFlags.WordBreak);
                    return;
                }
                var timeWidth = TimeWidth;
                var textWidth = Width - 2 * pad - timeWidth;
                using var line = new Pen(theme.IsHighContrast ? theme.Border : Color.FromArgb(70, theme.Border), 1f);
                // Whole rows only; the history has them all.
                for (var i = 0; i < _rows.Count; i++)
                {
                    var height = RowHeight(_rows[i], textWidth);
                    if (top + height > bottom) break;
                    if (i > 0) g.DrawLine(line, pad, top, Width - pad, top);
                    var y = top + Px(3);
                    DrawText(g, _rows[i].TimeText, _look.Small, new Rectangle(pad, y, timeWidth, height - Px(3)), theme.Muted);
                    DrawText(g, _rows[i].Text, _look.Small, new Rectangle(pad + timeWidth, y, textWidth, height - Px(3)), theme.Fore, TextFormatFlags.WordBreak);
                    top += height;
                }
            }
        }
    }
}
