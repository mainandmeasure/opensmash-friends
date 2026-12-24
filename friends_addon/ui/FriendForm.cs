using System.Drawing;
using System.Windows.Forms;

namespace OpenSmash.Launcher;

// The FRIENDS page's Add / Edit window, in the look of ui\Modern.cs.
internal sealed class FriendForm : Sheet
{
    readonly TextBox name = new() { Name = "friend-name", MaxLength = 32 };
    readonly TextBox address = new() { Name = "friend-address", MaxLength = 200, PlaceholderText = "203.0.113.7:39420  or  XXXXX-XXXXX" };
    readonly TextBox note = new() { Name = "friend-note", MaxLength = 80 };

    public string FriendName => name.Text.Trim();
    public string Code => OpenSmash.FriendsCore.Friends.CodeOf(address.Text);
    public string Note => note.Text.Trim();
    public string Room => OpenSmash.FriendsCore.Friends.CleanRoom(room.Text);
    readonly TextBox room = new() { Name = "friend-room", MaxLength = 32, PlaceholderText = "same as mine" };

    public FriendForm(string title, string friendName, string code, string friendNote, string friendRoom, float scale) : base(title, 440, scale)
    {
        void Line(string label, TextBox box, string value) { Title(label); box.Text = value; Field(box); }
        Line("NAME", name, friendName);
        Line("THEIR FRIEND CODE, ROOM CODE OR IP ADDRESS (empty: filled in when you play together)", address, code);
        Line("THEIR ROOM NAME (empty = same as mine)", room, friendRoom);
        Line("NOTE", note, friendNote);
        AcceptButton = Pill("save", "SAVE", true, () =>
        {
            if (FriendName.Length == 0) { Modern.Tell(this, "Type a name."); name.Focus(); return; }
            if (address.Text.Trim().Length > 0 && Code.Length == 0)
            {
                Modern.Tell(this, "That is not an IP address or a room code.");
                address.Focus();
                return;
            }
            DialogResult = DialogResult.OK;
        }, 22);
        Shown += (_, _) => (friendName.Length == 0 ? name : address).Focus();
        UiLocale.Attach(this);
    }
}
