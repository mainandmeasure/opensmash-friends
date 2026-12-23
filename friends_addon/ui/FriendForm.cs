using System.Drawing;
using System.Windows.Forms;

namespace OpenSmash.Launcher;

// The FRIENDS page's Add / Edit window, in HostJoinForm's look.
internal sealed class FriendForm : Form
{
    readonly TextBox name = new() { Name = "friend-name", MaxLength = 32 };
    readonly TextBox address = new() { Name = "friend-address", MaxLength = 200, PlaceholderText = "203.0.113.7:39420  or  XXXXX-XXXXX" };
    readonly TextBox note = new() { Name = "friend-note", MaxLength = 80 };

    public string FriendName => name.Text.Trim();
    public string Code => OpenSmash.FriendsCore.Friends.CodeOf(address.Text);
    public string Note => note.Text.Trim();
    public string Room => OpenSmash.FriendsCore.Friends.CleanRoom(room.Text);
    readonly TextBox room = new() { Name = "friend-room", MaxLength = 32, PlaceholderText = "same as mine" };

    public FriendForm(string title, string friendName, string code, string friendNote, string friendRoom, float scale)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg2;
        ForeColor = Theme.Text;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        int width = (int)(460 * scale), pad = (int)(20 * scale), gap = (int)(8 * scale);
        var rows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(pad) };

        void Field(string label, TextBox box, string value)
        {
            rows.Controls.Add(new Label
            {
                Text = label, ForeColor = Theme.Muted, Font = Theme.Body(14 * scale, true), AutoSize = true,
                MaximumSize = new Size(width, 0), Margin = new Padding(0, gap, 0, gap / 2)
            });
            box.Font = Theme.Body(18 * scale);
            box.BackColor = Theme.Bg3;
            box.ForeColor = Theme.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Width = width;
            box.Margin = new Padding(0);
            box.Text = value;
            rows.Controls.Add(box);
        }
        Field("NAME", name, friendName);
        Field("THEIR IP ADDRESS OR ROOM CODE (empty: filled in when you play together)", address, code);
        Field("THEIR ROOM NAME (empty = same as mine)", room, friendRoom);
        Field("NOTE", note, friendNote);

        var save = new Button
        {
            Name = "save", Text = "SAVE", Width = width, Height = (int)(40 * scale), FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent2,
            ForeColor = Theme.Text, Font = Theme.Body(15 * scale, true), Margin = new Padding(0, pad, 0, 0), UseVisualStyleBackColor = false
        };
        save.FlatAppearance.BorderSize = 0;
        save.Click += (_, _) =>
        {
            if (FriendName.Length == 0) { UiLocale.Message("Type a name.", "OpenSmash"); name.Focus(); return; }
            if (address.Text.Trim().Length > 0 && Code.Length == 0)
            {
                UiLocale.Message("That is not an IP address or a room code.", "OpenSmash");
                address.Focus();
                return;
            }
            DialogResult = DialogResult.OK;
        };
        rows.Controls.Add(save);

        Controls.Add(rows);
        AcceptButton = save;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };
        Shown += (_, _) => (friendName.Length == 0 ? name : address).Focus();
        UiLocale.Attach(this);
    }
}
