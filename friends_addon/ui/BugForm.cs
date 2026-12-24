// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;
using OpenSmash.Launcher;

namespace OpenSmash.Launcher
{
    internal sealed class BugForm : Sheet
    {
        sealed record Attachment(string Path, string Label, long Size, Bitmap? Thumb);

        readonly Engine _engine;
        readonly string _crash;
        readonly string _temp = Path.Combine(Path.GetTempPath(), "Friends-" + Guid.NewGuid().ToString("N"));
        readonly List<Attachment> _files = new();
        readonly TextBox _text = new()
        {
            Name = "description",
            MaxLength = BugWords.TextMax,
            ScrollBars = ScrollBars.Vertical,
            PlaceholderText = "Describe what you were doing and what went wrong…",
            AccessibleName = "What happened?"
        };
        readonly FlowLayoutPanel _strip;
        readonly Button _send;
        readonly System.Windows.Forms.Timer _close = new() { Interval = 12000 };
        bool _busy, _sent;

        public BugForm(Engine engine, float scale, string crash = "")
            : base(crash.Length == 0 ? "Report a bug" : "Smash crashed", 520, scale)
        {
            _engine = engine;
            _crash = crash;
            if (crash.Length != 0)
                Words("You can send a report with the logs of this crash.", 15, Theme.Text);
            var prompt = Words("What happened? What did you expect?", 15, Theme.Text);
            prompt.Margin = new Padding(0, Px(6), 0, Px(10));
            Field(_text, 7);
            _strip = Add(new FlowLayoutPanel
            {
                Name = "attachments",
                Visible = false,
                Size = new Size(Wide, Px(78)),
                Margin = new Padding(0, Px(10), 0, 0),
                WrapContents = false,
                BackColor = Color.Transparent
            });
            Row(("ADD FILES", false, Choose), ("PASTE PICTURE", false, () => Paste(true)));
            Words("Last game logs are included without names, addresses or messages.",
                13, Theme.Muted).Margin = new Padding(0, Px(14), 0, 0);
            Row(("SEND", true, SendBug), ("CANCEL", false, Close));
            _send = (Button)AcceptButton!;
            _send.Name = "send";
            AcceptButton = null;
            _text.TextChanged += (_, _) => Ready();
            _close.Tick += (_, _) => { _close.Stop(); Close(); };
            AllowDrop = true;
            DragEnter += (_, e) =>
            {
                try
                {
                    e.Effect = !_busy && !_sent && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                        ? DragDropEffects.Copy : DragDropEffects.None;
                }
                catch (ExternalException) { e.Effect = DragDropEffects.None; }
            };
            DragDrop += (_, e) =>
            {
                try
                {
                    if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
                }
                catch (Exception ex) when (InputError(ex)) { Modern.Tell(this, "Could not read those files."); }
            };
            Shown += (_, _) => _text.Focus();
            Ready();
        }

        int Px(int n) => (int)(n * S);

        static bool InputError(Exception e) => e is IOException or UnauthorizedAccessException
            or ArgumentException or ExternalException or InvalidOperationException
            or NotSupportedException or OutOfMemoryException or System.Security.SecurityException;

        void Ready() => _send.Enabled = !_busy && !_sent &&
            (_crash.Length != 0 || _files.Count != 0 || !string.IsNullOrWhiteSpace(_text.Text));

        void Busy(bool busy)
        {
            _busy = busy;
            Rows.Enabled = !busy;
            UseWaitCursor = busy;
            Ready();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (_busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter))
            {
                if (_send.Enabled) SendBug();
                return true;
            }
            if (keyData == (Keys.Control | Keys.V) && !_busy && !_sent && Paste(false)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Choose()
        {
            if (_busy || _sent) return;
            using var open = new OpenFileDialog
            {
                Title = "Add files",
                Multiselect = true,
                CheckFileExists = true,
                Filter = "Pictures, logs, videos and ZIP files|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.txt;*.log;*.mp4;*.webm;*.zip"
            };
            if (open.ShowDialog(this) == DialogResult.OK) AddFiles(open.FileNames);
        }

        bool Paste(bool pictureOnly)
        {
            try
            {
                if (!pictureOnly && Clipboard.ContainsFileDropList())
                {
                    AddFiles(Clipboard.GetFileDropList().Cast<string>().ToArray());
                    return true;
                }
                if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
                {
                    AddFiles(Array.Empty<string>(), image);
                    return true;
                }
                if (pictureOnly) Modern.Tell(this, "Copy a picture first.");
                return pictureOnly;
            }
            catch (Exception e) when (InputError(e) || e is System.Threading.ThreadStateException)
            {
                Modern.Tell(this, "Could not read the clipboard. Please try again.");
                return true;
            }
        }

        async void AddFiles(string[] paths, Image? pasted = null)
        {
            if (_busy || _sent) { pasted?.Dispose(); return; }
            int count = pasted == null ? paths.Length : 1;
            if (_files.Count + count > BugWords.FilesMax)
            {
                pasted?.Dispose();
                Modern.Tell(this, "Choose at most 6 files.");
                return;
            }
            Busy(true);
            var added = new List<Attachment>();
            try
            {
                long total = _files.Sum(f => f.Size);
                string? error = await Task.Run(() =>
                {
                    for (int i = 0; i < count; i++)
                    {
                        string path = pasted == null ? paths[i] : "";
                        string label = pasted == null ? Path.GetFileName(path) : "Pasted picture";
                        string ext = Path.GetExtension(path);
                        if (pasted == null)
                        {
                            if (BugWords.TypeOf(ext) < 0) return "That kind of file cannot go with a report.";
                            if (new FileInfo(path).Length > BugWords.FileMax) return "Each file can be at most 8 MB.";
                        }

                        Attachment file;
                        if (pasted != null) file = SavePicture(pasted, label);
                        else if (BugWords.Picture(ext))
                        {
                            using var image = LoadPicture(path);
                            file = SavePicture(image, label);
                        }
                        else file = new Attachment(path, label, new FileInfo(path).Length, null);

                        added.Add(file);
                        if (file.Size > BugWords.FileMax) return "Each file can be at most 8 MB.";
                        if ((total += file.Size) > BugWords.TotalMax) return "The files together can be at most 16 MB.";
                    }
                    return null;
                });
                if (IsDisposed) return;
                if (error != null) { Modern.Tell(this, error); return; }
                _files.AddRange(added);
                added.Clear();
                ShowFiles();
            }
            catch (Exception e) when (InputError(e))
            {
                if (!IsDisposed) Modern.Tell(this, "Could not open a file or picture. Check its format and size.");
            }
            finally
            {
                pasted?.Dispose();
                foreach (var file in added) Release(file);
                if (!IsDisposed) Busy(false);
            }
        }

        static Image LoadPicture(string path)
        {
            if (Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase))
                return WebPicture.Open(path);
            return Image.FromFile(path);
        }

        Attachment SavePicture(Image image, string label)
        {
            int width = image.Width, height = image.Height;
            if (width < 1 || height < 1 || (long)width * height > 40_000_000)
                throw new ArgumentException("Picture too large.");

            Directory.CreateDirectory(_temp);
            string stem = Path.Combine(_temp, Guid.NewGuid().ToString("N"));
            string path = stem + ".png";

            // Drawing into a fresh bitmap leaves camera tags and original chunks behind.
            using var clean = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(clean))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(image, new Rectangle(0, 0, width, height),
                    0, 0, width, height, GraphicsUnit.Pixel);
            }
            clean.Save(path, ImageFormat.Png);
            if (new FileInfo(path).Length > 4 * BugWords.MB)
            {
                File.Delete(path);
                path = stem + ".jpg";
                using var flat = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(flat))
                {
                    g.Clear(Color.White);
                    g.DrawImageUnscaled(clean, 0, 0);
                }
                var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                using var options = new EncoderParameters(1);
                options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                flat.Save(path, jpeg, options);
            }
            long size = new FileInfo(path).Length;
            float ratio = Math.Min(1f, 144f / Math.Max(width, height));
            var thumb = new Bitmap(Math.Max(1, (int)(width * ratio)), Math.Max(1, (int)(height * ratio)));
            using (var g = Graphics.FromImage(thumb))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(clean, 0, 0, thumb.Width, thumb.Height);
            }
            return new Attachment(path, label, size, thumb);
        }

        void Release(Attachment file)
        {
            file.Thumb?.Dispose();
            if (file.Thumb == null) return;
            try { File.Delete(file.Path); }
            catch (Exception e) when (InputError(e)) { }
        }

        void ShowFiles()
        {
            _strip.SuspendLayout();
            try
            {
                while (_strip.Controls.Count > 0) _strip.Controls[0].Dispose();
                int gap = Px(6), width = (Wide - 5 * gap) / 6;
                foreach (var file in _files)
                {
                    var tile = new Panel
                    {
                        Size = new Size(width, _strip.Height),
                        BackColor = Modern.Field,
                        Margin = new Padding(0, 0, gap, 0),
                        AccessibleName = file.Label
                    };
                    if (file.Thumb != null)
                        tile.Controls.Add(new PictureBox
                        {
                            Dock = DockStyle.Fill, Image = file.Thumb,
                            SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = file.Label
                        });
                    else
                        tile.Controls.Add(new Label
                        {
                            Dock = DockStyle.Fill,
                            Text = Path.GetExtension(file.Path).TrimStart('.').ToUpperInvariant(),
                            TextAlign = ContentAlignment.MiddleCenter,
                            ForeColor = Theme.Text, Font = Theme.Body(13 * S, true),
                            AccessibleName = file.Label
                        });
                    var remove = new PillButton
                    {
                        Text = "×", AccessibleName = "Remove " + file.Label,
                        Bounds = new Rectangle(width - Px(24), 0, Px(24), Px(24)),
                        Font = Theme.Body(14 * S, true)
                    };
                    remove.Click += (_, _) =>
                    {
                        if (_busy || _sent) return;
                        _files.Remove(file);
                        ShowFiles();
                        Release(file);
                    };
                    tile.Controls.Add(remove);
                    remove.BringToFront();
                    _strip.Controls.Add(tile);
                }
            }
            finally { _strip.ResumeLayout(); }
            _strip.Visible = _files.Count != 0;
            Ready();
        }

        async void SendBug()
        {
            if (_busy || _sent || !_send.Enabled) return;
            var draft = new BugDraft
            {
                Text = _text.Text,
                Event = _crash,
                Files = _files.Select(f => f.Path).ToList()
            };
            Busy(true);
            try
            {
                var result = await _engine.KeepBugAsync(draft);
                if (IsDisposed) return;
                if (!result.Kept) { Modern.Tell(this, result.Why); return; }
                _sent = true;
                AllowDrop = false;
                Rows.SuspendLayout();
                try
                {
                    while (Rows.Controls.Count > 0) Rows.Controls[0].Dispose();
                    Rows.AutoScroll = false;
                    Rows.AutoSize = true;
                    Words("Thank you!", 20, Theme.Text);
                    Words(_engine.BugGoes(), 15, Theme.Muted);
                    Row(("SAVE A COPY", false, SaveCopy), ("CLOSE", true, Close));
                }
                finally { Rows.ResumeLayout(true); }
                _close.Start();
            }
            catch (Exception e) when (InputError(e))
            {
                if (!IsDisposed) Modern.Tell(this, "Could not save the report. Please try again.");
            }
            finally
            {
                if (!IsDisposed)
                {
                    _busy = false;
                    Rows.Enabled = true;
                    UseWaitCursor = false;
                    if (!_sent) Ready();
                }
            }
        }

        void SaveCopy()
        {
            _close.Stop();
            string to = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "OpenSmash Friends bug report.zip");
            if (Engine.CopyBug(_engine.BugsHome, to)) { try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + to + "\""); } catch (System.ComponentModel.Win32Exception) { } }
            else Modern.Tell(this, "The copy could not be saved. The report itself is kept.");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _close.Dispose();
                foreach (var file in _files) Release(file);
                _files.Clear();
                try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); }
                catch (Exception e) when (InputError(e)) { }
            }
            base.Dispose(disposing);
        }

        // GDI+ has no WebP decoder. Use the Windows Imaging Component codec when installed.
        static class WebPicture
        {
            static readonly Guid Factory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
            static readonly Guid FactoryInterface = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
            static readonly Guid Bgra = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");

            [DllImport("ole32.dll")]
            static extern int CoCreateInstance(in Guid cls, nint outer, uint context, in Guid iid, out nint result);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            delegate int Decoder(nint self, [MarshalAs(UnmanagedType.LPWStr)] string path,
                nint vendor, uint access, uint cache, out nint decoder);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            delegate int Frame(nint self, uint index, out nint frame);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            delegate int Converter(nint self, out nint converter);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            delegate int Initialize(nint self, nint source, in Guid format, uint dither,
                nint palette, double alpha, uint translation);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            delegate int GetSize(nint self, out uint width, out uint height);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            delegate int Copy(nint self, nint rect, uint stride, uint size, nint pixels);

            static T Method<T>(nint obj, int slot) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(
                    Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));

            public static Bitmap Open(string path)
            {
                nint factory = 0, decoder = 0, frame = 0, converter = 0;
                try
                {
                    Marshal.ThrowExceptionForHR(CoCreateInstance(Factory, 0, 1, FactoryInterface, out factory));
                    Marshal.ThrowExceptionForHR(Method<Decoder>(factory, 3)(factory, path, 0, 0x80000000, 0, out decoder));
                    Marshal.ThrowExceptionForHR(Method<Frame>(decoder, 13)(decoder, 0, out frame));
                    Marshal.ThrowExceptionForHR(Method<GetSize>(frame, 3)(frame, out uint w, out uint h));
                    if (w == 0 || h == 0 || (ulong)w * h > 40_000_000)
                        throw new ArgumentException("Picture too large.");
                    Marshal.ThrowExceptionForHR(Method<Converter>(factory, 10)(factory, out converter));
                    Marshal.ThrowExceptionForHR(Method<Initialize>(converter, 8)(converter, frame, Bgra, 0, 0, 0, 0));

                    var bitmap = new Bitmap((int)w, (int)h, PixelFormat.Format32bppArgb);
                    try
                    {
                        var data = bitmap.LockBits(new Rectangle(0, 0, (int)w, (int)h),
                            ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            if (data.Stride <= 0) throw new ArgumentException("Invalid picture stride.");
                            Marshal.ThrowExceptionForHR(Method<Copy>(converter, 7)(converter, 0,
                                (uint)data.Stride, checked((uint)data.Stride * h), data.Scan0));
                        }
                        finally { bitmap.UnlockBits(data); }
                        return bitmap;
                    }
                    catch { bitmap.Dispose(); throw; }
                }
                finally
                {
                    if (converter != 0) Marshal.Release(converter);
                    if (frame != 0) Marshal.Release(frame);
                    if (decoder != 0) Marshal.Release(decoder);
                    if (factory != 0) Marshal.Release(factory);
                }
            }
        }
    }
}
