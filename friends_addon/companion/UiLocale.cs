namespace OpenSmash.Launcher
{
    // The launcher translates its texts; the companion's own window is in English. Theme.cs (the launcher's, 0.6.3) and
    // ui\ call these.
    static class UiLocale
    {
        public static string Language => "en";
        public static string Text(string text) => text;
        public static void Message(string text, string title) => MessageBox.Show(Form.ActiveForm, text, title);
        public static void Attach(Form form) { }
    }
}
