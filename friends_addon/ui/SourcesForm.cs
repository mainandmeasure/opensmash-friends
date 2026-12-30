// SPDX-License-Identifier: GPL-3.0-or-later
// Settings -> Manage Sources modal: frosted-glass light card styled directly after Mic & Sound and Easy Setup.
// Lets the player toggle custom feed sources, add/edit/remove github_releases / rss / json_feed URLs,
// trigger Sync Now, and inspect last_ok_at / last_error status pills without blocking the launcher.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    internal sealed class SourcesForm : Form
    {
        static Color Surface => Modern.Surface;
        static Color CardBg => Modern.Field;
        static Color BorderSoft => Modern.Edge;
        static Color TextInk => Modern.Ink;
        static Color TextSoft => Modern.MutedInk;
        static Color Cyan => Modern.Cyan;
        static Color CyanDark => Modern.CyanHover;
        static Color Green => Modern.Green;
        static Color GreenSoft => Look.Dark ? Color.FromArgb(28, 72, 54) : Color.FromArgb(224, 248, 236);
        static Color GreenInk => Look.Dark ? Color.FromArgb(108, 242, 168) : Color.FromArgb(20, 122, 72);
        static Color RedSoft => Look.Dark ? Color.FromArgb(84, 34, 42) : Color.FromArgb(253, 232, 232);
        static Color RedInk => Look.Dark ? Color.FromArgb(255, 138, 148) : Color.FromArgb(185, 28, 28);
        static Color PillBg => Modern.Raised;

        readonly CatalogDb _db;
        readonly float _s;
        readonly FlowLayoutPanel _list;
        readonly Label _statusLabel;
        readonly Button _syncBtn;
        readonly Panel _editorPanel;
        readonly TextBox _nameBox, _urlBox;
        readonly ComboBox _kindBox;
        readonly PillToggle _enabledToggle;
        readonly Label _editorHeading, _errorLabel;
        long? _editingId;
        bool _syncing;

        public bool Changed { get; private set; }

        public SourcesForm(CatalogDb db, float scale)
        {
            _db = db;
            _s = Math.Max(1f, scale);
            Text = "Manage Sources";
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Surface;
            ForeColor = TextInk;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            Size = new Size(Px(660), Px(640));
            KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

            Modern.Movable(this, this, p => p.Y < Px(56));

            // Close button (top-right)
            var closeBtn = new Button
            {
                Text = "\u2715",
                FlatStyle = FlatStyle.Flat,
                ForeColor = TextSoft,
                BackColor = Surface,
                Font = new Font("Segoe UI", 12 * _s, FontStyle.Regular, GraphicsUnit.Pixel),
                Size = new Size(Px(32), Px(32)),
                Location = new Point(Width - Px(48), Px(14)),
                Cursor = Cursors.Hand,
                TabStop = false,
            };
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.FlatAppearance.MouseOverBackColor = Modern.Raised;
            closeBtn.Click += (_, _) => Close();
            Controls.Add(closeBtn);

            // Top action bar: Sync Now + Add Source + summary
            _syncBtn = MakeCyanButton("Check for Updates / Sync Now", Px(236), Px(36));
            _syncBtn.Location = new Point(Px(24), Px(64));
            _syncBtn.Click += async (_, _) => await RunSyncAsync();
            Controls.Add(_syncBtn);

            var addBtn = MakeLightButton("+ Add Source", Px(124), Px(36));
            addBtn.Location = new Point(Px(270), Px(64));
            addBtn.Click += (_, _) => OpenEditor(null);
            Controls.Add(addBtn);

            _statusLabel = new Label
            {
                AutoSize = false,
                Location = new Point(Px(404), Px(64)),
                Size = new Size(Px(232), Px(36)),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = TextSoft,
                Font = new Font("Segoe UI", 12 * _s, FontStyle.Regular, GraphicsUnit.Pixel),
                BackColor = Color.Transparent,
            };
            Controls.Add(_statusLabel);

            // Inline Add / Edit Source card (collapsible)
            _editorPanel = new Panel
            {
                Location = new Point(Px(24), Px(110)),
                Size = new Size(Width - Px(48), Px(166)),
                BackColor = CardBg,
                Visible = false,
            };
            _editorPanel.Paint += (_, e) =>
            {
                Modern.Smooth(e.Graphics);
                Modern.Line(e.Graphics, new RectangleF(0.5f, 0.5f, _editorPanel.Width - 1, _editorPanel.Height - 1), Px(10), Cyan, 1.4f);
            };
            _editorHeading = new Label
            {
                Text = "ADD CUSTOM SOURCE",
                Location = new Point(Px(14), Px(10)),
                Size = new Size(Px(300), Px(18)),
                ForeColor = TextSoft,
                Font = new Font("Segoe UI Semibold", 11 * _s, FontStyle.Bold, GraphicsUnit.Pixel),
            };
            _nameBox = MakeInput(Px(14), Px(32), Px(270), "Source name (e.g. OpenSmash Releases)");
            _kindBox = new ComboBox
            {
                Location = new Point(Px(294), Px(32)),
                Size = new Size(Px(190), Px(28)),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 13 * _s, FontStyle.Regular, GraphicsUnit.Pixel),
                BackColor = CardBg,
                ForeColor = TextInk,
            };
            _kindBox.Items.AddRange(new object[] { "github_releases", "rss", "json_feed" });
            _kindBox.SelectedIndex = 0;

            _enabledToggle = new PillToggle(_s) { Location = new Point(Px(502), Px(34)), Checked = true };
            var enabledLbl = new Label
            {
                Text = "Enabled",
                Location = new Point(Px(550), Px(36)),
                Size = new Size(Px(56), Px(22)),
                ForeColor = TextSoft,
                Font = new Font("Segoe UI", 12 * _s, FontStyle.Regular, GraphicsUnit.Pixel),
            };

            _urlBox = MakeInput(Px(14), Px(70), _editorPanel.Width - Px(28), "https://api.github.com/repos/owner/repo/releases");
            _errorLabel = new Label
            {
                Location = new Point(Px(14), Px(104)),
                Size = new Size(Px(360), Px(22)),
                ForeColor = RedInk,
                Font = new Font("Segoe UI", 11.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel),
            };
            var cancelEdit = MakeLightButton("Cancel", Px(90), Px(32));
            cancelEdit.Location = new Point(_editorPanel.Width - Px(204), Px(124));
            cancelEdit.Click += (_, _) => CloseEditor();
            var saveEdit = MakeCyanButton("Save", Px(96), Px(32));
            saveEdit.Location = new Point(_editorPanel.Width - Px(108), Px(124));
            saveEdit.Click += (_, _) => SaveEditor();

            _editorPanel.Controls.AddRange(new Control[] { _editorHeading, _nameBox, _kindBox, _enabledToggle, enabledLbl, _urlBox, _errorLabel, cancelEdit, saveEdit });
            Controls.Add(_editorPanel);

            // Scrollable source list
            _list = new FlowLayoutPanel
            {
                Location = new Point(Px(24), Px(112)),
                Size = new Size(Width - Px(48), Height - Px(184)),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Surface,
            };
            Controls.Add(_list);

            // Full-width cyan DONE button (matching Mic & Sound mockup)
            var doneBtn = MakeCyanButton("DONE", Width - Px(48), Px(40));
            doneBtn.Location = new Point(Px(24), Height - Px(56));
            doneBtn.Click += (_, _) => Close();
            Controls.Add(doneBtn);

            RebuildList();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Modern.Round(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Modern.Smooth(e.Graphics);
            // Vertical cyan accent bar + title (matching Mic & Sound / Easy Setup mockups)
            Modern.Fill(e.Graphics, new RectangleF(Px(24), Px(18), Px(4), Px(24)), Px(2), Cyan);
            using var titleFont = new Font("Segoe UI Semibold", 18 * _s, FontStyle.Bold, GraphicsUnit.Pixel);
            using var ink = new SolidBrush(TextInk);
            e.Graphics.DrawString("Settings  \u2022  Manage Sources", titleFont, ink, Px(36), Px(18));
            using var border = new Pen(BorderSoft, 1f);
            e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }

        int Px(float v) => (int)MathF.Round(v * _s);

        TextBox MakeInput(int x, int y, int w, string placeholder) => new()
        {
            Location = new Point(x, y),
            Size = new Size(w, Px(28)),
            Font = new Font("Segoe UI", 13 * _s, FontStyle.Regular, GraphicsUnit.Pixel),
            BackColor = CardBg,
            ForeColor = TextInk,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = placeholder,
        };

        Button MakeCyanButton(string text, int w, int h)
        {
            var b = new Button
            {
                Text = text,
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = Cyan,
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 13 * _s, FontStyle.Bold, GraphicsUnit.Pixel),
                Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = CyanDark;
            return b;
        }

        Button MakeLightButton(string text, int w, int h)
        {
            var b = new Button
            {
                Text = text,
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = CardBg,
                ForeColor = TextInk,
                Font = new Font("Segoe UI Semibold", 12.5f * _s, FontStyle.Bold, GraphicsUnit.Pixel),
                Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = BorderSoft;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.MouseOverBackColor = PillBg;
            return b;
        }

        void OpenEditor(CustomSourceRow? src)
        {
            _editingId = src?.Id;
            _editorHeading.Text = src == null ? "ADD CUSTOM SOURCE" : "EDIT CUSTOM SOURCE";
            _nameBox.Text = src?.Name ?? "";
            _urlBox.Text = src?.Url ?? "";
            _kindBox.SelectedItem = src?.Kind ?? "github_releases";
            if (_kindBox.SelectedIndex < 0) _kindBox.SelectedIndex = 0;
            _enabledToggle.Checked = src?.Enabled ?? true;
            _errorLabel.Text = "";
            _editorPanel.Visible = true;
            _list.Location = new Point(Px(24), Px(286));
            _list.Size = new Size(Width - Px(48), Height - Px(358));
            _nameBox.Focus();
        }

        void CloseEditor()
        {
            _editorPanel.Visible = false;
            _editingId = null;
            _list.Location = new Point(Px(24), Px(112));
            _list.Size = new Size(Width - Px(48), Height - Px(184));
        }

        void SaveEditor()
        {
            string name = _nameBox.Text.Trim(), url = _urlBox.Text.Trim(), kind = _kindBox.SelectedItem?.ToString() ?? "github_releases";
            if (name.Length == 0 || url.Length == 0) { _errorLabel.Text = "Please enter both a source name and URL."; return; }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            { _errorLabel.Text = "Feed URL must start with https://"; return; }
            if (kind == "github_releases" && FeedFetcher.TrustedGitHubApiRepo(url) == null)
            { _errorLabel.Text = "GitHub sources must use https://api.github.com/repos/owner/repo/releases"; return; }

            try
            {
                if (_editingId is { } id) _db.UpdateSource(id, name, url, kind, _enabledToggle.Checked);
                else _db.AddSource(name, url, kind, _enabledToggle.Checked);
                Changed = true;
                CloseEditor();
                RebuildList();
            }
            catch (Exception ex) { _errorLabel.Text = ex.Message; }
        }

        async Task RunSyncAsync()
        {
            if (_syncing) return;
            _syncing = true;
            _syncBtn.Enabled = false;
            _syncBtn.Text = "Syncing...";
            _statusLabel.Text = "Checking enabled feeds...";
            try
            {
                var summary = await CatalogSync.SyncAllAsync(_db,
                    browserFeed: DownloadConfirmation.BrowserFeedReader(this, interactive: true));
                Changed = true;
                _statusLabel.Text = summary.Errors.Count > 0
                    ? $"Checked {summary.SourcesChecked} \u2022 {summary.ChangedCount} new \u2022 {summary.Errors.Count} err"
                    : $"Checked {summary.SourcesChecked} \u2022 {summary.ChangedCount} updated";
                RebuildList();
            }
            catch (Exception ex) { _statusLabel.Text = ex.Message; }
            finally
            {
                _syncing = false;
                if (!IsDisposed) { _syncBtn.Enabled = true; _syncBtn.Text = "Check for Updates / Sync Now"; }
            }
        }

        void RebuildList()
        {
            _list.SuspendLayout();
            foreach (Control c in _list.Controls) c.Dispose();
            _list.Controls.Clear();

            var sources = _db.ListSources();
            if (_statusLabel.Text.Length == 0)
                _statusLabel.Text = $"{sources.Count(s => s.Enabled)} of {sources.Count} enabled";

            int cardW = _list.Width - Px(22);
            foreach (var src in sources)
            {
                var row = new Panel
                {
                    Size = new Size(cardW, Px(82)),
                    Margin = new Padding(0, 0, 0, Px(8)),
                    BackColor = CardBg,
                };
                row.Paint += (_, e) =>
                {
                    Modern.Smooth(e.Graphics);
                    Modern.Line(e.Graphics, new RectangleF(0.5f, 0.5f, row.Width - 1, row.Height - 1), Px(10), BorderSoft, 1f);
                };

                var titleLbl = new Label
                {
                    Text = src.Name,
                    Location = new Point(Px(14), Px(10)),
                    Size = new Size(Px(230), Px(22)),
                    ForeColor = TextInk,
                    Font = new Font("Segoe UI Semibold", 13.5f * _s, FontStyle.Bold, GraphicsUnit.Pixel),
                    AutoEllipsis = true,
                };

                var kindPill = MakePill(src.Kind, PillBg, TextSoft, Px(248), Px(10));

                string pillText;
                Color pillBack, pillFore;
                if (DownloadConfirmation.BrowserFeedsEnabled && src.LastError?.StartsWith("Challenged:", StringComparison.Ordinal) == true)
                {
                    pillText = "Challenged";
                    pillBack = RedSoft; pillFore = RedInk;
                }
                else if (DownloadConfirmation.BrowserFeedsEnabled && src.LastError?.StartsWith("Blocked:", StringComparison.Ordinal) == true)
                {
                    pillText = "Blocked";
                    pillBack = RedSoft; pillFore = RedInk;
                }
                else if (!string.IsNullOrEmpty(src.LastError))
                {
                    pillText = "Error: " + (src.LastError.Length > 22 ? src.LastError[..22] + "..." : src.LastError);
                    pillBack = RedSoft; pillFore = RedInk;
                }
                else if (!string.IsNullOrEmpty(src.LastOkAt))
                {
                    string t = DateTime.TryParse(src.LastOkAt, out var dt) ? dt.ToLocalTime().ToString("t") : src.LastOkAt;
                    pillText = DownloadConfirmation.BrowserFeedsEnabled && src.Cursor == "browser:rss" ? "OK · Browser RSS" :
                        DownloadConfirmation.BrowserFeedsEnabled && src.Cursor == "browser:wp-rest" ? "OK · Browser REST" : "\u2713 Synced " + t;
                    pillBack = GreenSoft; pillFore = GreenInk;
                }
                else
                {
                    pillText = "Ready to sync";
                    pillBack = PillBg; pillFore = TextSoft;
                }
                var syncPill = MakePill(pillText, pillBack, pillFore, Px(14), Px(54));

                var urlLbl = new Label
                {
                    Text = src.Url,
                    Location = new Point(Px(14), Px(33)),
                    Size = new Size(cardW - Px(190), Px(18)),
                    ForeColor = TextSoft,
                    Font = new Font("Segoe UI", 11.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel),
                    AutoEllipsis = true,
                };

                var editBtn = MakeLightButton("Edit", Px(52), Px(28));
                editBtn.Location = new Point(cardW - Px(170), Px(27));
                editBtn.Click += (_, _) => OpenEditor(src);

                var delBtn = MakeLightButton("Del", Px(46), Px(28));
                delBtn.Location = new Point(cardW - Px(112), Px(27));
                delBtn.ForeColor = RedInk;
                delBtn.Click += (_, _) =>
                {
                    if (Modern.Ask(this, "Remove source?", $"Remove \"{src.Name}\" and its cached catalog entries?", "REMOVE", "CANCEL") == 0)
                    {
                        _db.DeleteSource(src.Id);
                        Changed = true;
                        RebuildList();
                    }
                };

                var toggle = new PillToggle(_s)
                {
                    Location = new Point(cardW - Px(56), Px(29)),
                    Checked = src.Enabled,
                };
                toggle.Toggled += (_, on) =>
                {
                    _db.ToggleSource(src.Id, on);
                    Changed = true;
                    _statusLabel.Text = $"{_db.ListSources().Count(s => s.Enabled)} of {sources.Count} enabled";
                };

                row.Controls.AddRange(new Control[] { titleLbl, kindPill, urlLbl, syncPill, editBtn, delBtn, toggle });
                _list.Controls.Add(row);
            }
            _list.ResumeLayout();
        }

        Label MakePill(string text, Color bg, Color fg, int x, int y) => new()
        {
            Text = "  " + text + "  ",
            AutoSize = true,
            Location = new Point(x, y),
            BackColor = bg,
            ForeColor = fg,
            Padding = new Padding(Px(3), Px(2), Px(3), Px(2)),
            Font = new Font("Segoe UI Semibold", 11 * _s, FontStyle.Bold, GraphicsUnit.Pixel),
        };

        sealed class PillToggle : Control
        {
            bool _checked;
            public event EventHandler<bool>? Toggled;
            public bool Checked { get => _checked; set { _checked = value; Invalidate(); } }
            public PillToggle(float s)
            {
                Size = new Size((int)(44 * s), (int)(24 * s));
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
            }
            protected override void OnClick(EventArgs e) { _checked = !_checked; Invalidate(); Toggled?.Invoke(this, _checked); base.OnClick(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Modern.Smooth(e.Graphics);
                Modern.Fill(e.Graphics, new RectangleF(0, 0, Width, Height), Height / 2f, _checked ? Green : Modern.SwitchOff);
                float d = Height - 6;
                float x = _checked ? Width - d - 3 : 3;
                Modern.Fill(e.Graphics, new RectangleF(x, 3, d, d), d / 2f, Color.White);
            }
        }
    }
}
