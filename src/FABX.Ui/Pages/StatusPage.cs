using System;
using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>"Estado": whether the PC is protected, a new version if there is one, what FABX watches and the latest alerts.</summary>
    internal sealed class StatusPage : StackPage
    {
        private readonly StatusHeader _header;
        private readonly UpdateStrip _update;
        private readonly RowsPanel _watched;
        private readonly RowsPanel _recent;
        private UpdateStage _stage;

        /// <param name="seeAll">The user wants the whole history.</param>
        public StatusPage(ThemedForm window, Action seeAll) : base(window)
        {
            Stack(_header = new StatusHeader(window), 0);
            Stack(_update = new UpdateStrip(window), 18);
            Stack(window.NewText(T.WatchTitle, Look.Strong), 24);
            Stack(_watched = new RowsPanel(Look, T.WatchTitle, new[] { RowsPanel.Content, RowsPanel.Rest, RowsPanel.Content }, padding: 9, lines: true), 7);
            Stack(new HeadingRow(Look, window.NewText(T.RecentTitle, Look.Strong), window.MakeLink(T.RecentAll, seeAll)), 20);
            Stack(_recent = new RowsPanel(Look, T.RecentTitle, new[] { RowsPanel.Content, 140, RowsPanel.Rest, RowsPanel.Content }, padding: 7, lines: true), 4);
        }

        /// <param name="speak">Tell a screen reader what changed: the state, and each step of an update (not every percent of its download).</param>
        /// <returns>Whether the state is another one.</returns>
        public bool SetData(DashboardView view, bool speak)
        {
            var headline = _header.Headline;
            var stage = _stage;
            _stage = view.Update?.Stage ?? UpdateStage.None;
            _header.SetData(view);
            _update.SetData(view.Update);
            ShowPart(_update, view.Update != null);
            _watched.SetRows(view.Watched);
            _recent.SetRows(view.Recent, view.RecentEmpty);
            PerformLayout();
            var changed = headline != _header.Headline;
            if (speak && changed) _header.Notify();
            if (speak && view.Update != null && _stage != stage) _update.Notify();
            return changed;
        }

        /// <summary>The state in one line: a small mark, a headline, what it means and, when something waits, a button.</summary>
        private sealed class StatusHeader : Panel
        {
            private readonly ThemedForm _window;
            private readonly Label _headline;
            private readonly Label _detail;
            private readonly Button _action;
            private DashboardLevel _level = DashboardLevel.Offline;
            private string? _actionId;

            public StatusHeader(ThemedForm window)
            {
                _window = window;
                DoubleBuffered = true;
                ResizeRedraw = true;
                BackColor = Color.Transparent;
                AccessibleRole = AccessibleRole.Grouping;
                _headline = window.NewText("", window.Look.Title);
                _detail = window.NewText("", color: c => c.Muted);
                _action = window.MakeButton("", primary: true);
                _action.Visible = false;
                _action.Click += (_, _) => { if (_actionId != null) window.Choose(_actionId); };
                Controls.Add(_headline);
                Controls.Add(_detail);
                Controls.Add(_action);
            }

            private Look Look => _window.Look;
            private int Mark => Look.Px(40);
            private int TextLeft => Mark + Look.Px(14);
            public string Headline => _headline.Text;
            public void Notify() => AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);

            public void SetData(DashboardView view)
            {
                _level = view.Level;
                _headline.Text = view.Headline;
                _detail.Text = view.Detail;
                _actionId = view.ActionId;
                _action.Text = view.ActionText ?? "";
                _action.Visible = view.ActionText != null;
                AccessibleName = ThemedForm.Caption + ": " + view.Headline + ". " + view.Detail;
                PerformLayout();
                Invalidate();
            }

            private int TextWidth(int width) =>
                Math.Max(Look.Px(80), width - TextLeft - (_actionId == null ? 0 : _action.PreferredSize.Width + Look.Px(14)));

            private int HeadlineHeight(int width) => HeightAt(_headline, TextWidth(width));
            private int DetailHeight(int width) => HeightAt(_detail, TextWidth(width));

            public override Size GetPreferredSize(Size proposedSize) =>
                new(proposedSize.Width, Math.Max(Math.Max(Mark, HeadlineHeight(proposedSize.Width) + DetailHeight(proposedSize.Width)), _actionId == null ? 0 : _action.PreferredSize.Height));

            protected override void OnLayout(LayoutEventArgs levent)
            {
                var (width, headline, detail) = (TextWidth(Width), HeadlineHeight(Width), DetailHeight(Width));
                var top = Math.Max(0, (Height - headline - detail) / 2);
                _headline.SetBounds(TextLeft, top, width, headline);
                _detail.SetBounds(TextLeft + Look.Px(1), top + headline, width, detail);
                _action.Location = new Point(Width - _action.PreferredSize.Width, (Height - _action.PreferredSize.Height) / 2);
                base.OnLayout(levent);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                var theme = Look.Theme;
                Draw.Smooth(g);
                var box = new Rectangle(0, (Height - Mark) / 2, Mark, Mark);
                var radius = Look.Px(6);
                // Green, red or grey; in high contrast, the outline and the mark alone say it (and the words, always).
                var fill = _level switch { DashboardLevel.Protected => theme.Accent, DashboardLevel.Attention => theme.Danger, _ => theme.Muted };
                var mark = theme.IsHighContrast ? theme.Fore : _level == DashboardLevel.Protected ? theme.AccentFore : theme.Back;
                if (theme.IsHighContrast) Draw.Outline(g, box, radius, theme.Fore, Math.Max(1, Look.Px(1)));
                else
                {
                    using var path = Draw.RoundRect(box, radius);
                    using var brush = new SolidBrush(fill);
                    g.FillPath(brush, path);
                }
                var width = Mark * 0.085f;
                using var pen = Draw.RoundPen(mark, width);
                switch (_level)
                {
                    case DashboardLevel.Protected:
                        Draw.Check(g, box, mark, width);
                        break;
                    case DashboardLevel.Attention:
                        g.DrawLine(pen, Draw.At(box, 0.5f, 0.27f), Draw.At(box, 0.5f, 0.55f));
                        using (var dot = new SolidBrush(mark))
                        {
                            var at = Draw.At(box, 0.5f, 0.72f);
                            g.FillEllipse(dot, at.X - width * 0.65f, at.Y - width * 0.65f, width * 1.3f, width * 1.3f);
                        }
                        break;
                    default:
                        g.DrawLine(pen, Draw.At(box, 0.30f, 0.5f), Draw.At(box, 0.70f, 0.5f));
                        break;
                }
            }
        }

        /// <summary>A strip about a new version: what there is or how it goes, and its button while there is something to press.</summary>
        private sealed class UpdateStrip : Panel
        {
            private readonly ThemedForm _window;
            private readonly Label _text;
            private readonly Button _button;
            private bool _failed;
            private bool _hasButton;

            public UpdateStrip(ThemedForm window)
            {
                _window = window;
                _text = window.NewText("");
                _button = window.MakeButton("", primary: true);
                _button.Click += (_, _) => window.Choose(DashboardActions.Update);
                Controls.Add(_text);
                Controls.Add(_button);
                Visible = false;
                window.Themed(ApplyColours);
            }

            private Look Look => _window.Look;

            private void ApplyColours()
            {
                BackColor = Look.Theme.Side;
                _text.ForeColor = _failed ? Look.Theme.Danger : Look.Theme.Fore;
            }

            public void Notify() => AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);

            public void SetData(UpdateView? update)
            {
                _failed = update?.Stage == UpdateStage.Failed;
                _hasButton = update?.ActionText != null;
                _text.Text = update?.Text ?? "";
                _button.Text = update?.ActionText ?? "";
                _button.Visible = _hasButton;
                AccessibleName = _text.Text;
                ApplyColours();
                PerformLayout();
            }

            private int Pad => Look.Px(12);

            private int TextWidth(int width) => Math.Max(Look.Px(60), width - 2 * Pad - (_hasButton ? _button.PreferredSize.Width + Pad : 0));

            public override Size GetPreferredSize(Size proposedSize) =>
                new(proposedSize.Width, Math.Max(HeightAt(_text, TextWidth(proposedSize.Width)), _button.PreferredSize.Height) + 2 * Look.Px(8));

            protected override void OnLayout(LayoutEventArgs levent)
            {
                var height = HeightAt(_text, TextWidth(Width));
                _text.SetBounds(Pad, (Height - height) / 2, TextWidth(Width), height);
                _button.Location = new Point(Width - Pad - _button.PreferredSize.Width, (Height - _button.PreferredSize.Height) / 2);
                base.OnLayout(levent);
            }
        }
    }
}
