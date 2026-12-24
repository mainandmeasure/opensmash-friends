namespace OpenSmash.Launcher
{
    // The launcher translates its texts; the companion's own window is in English. Theme.cs (the launcher's, 0.6.3) and
    // ui\ call these.
    static class UiLocale
    {
        public static string Language => "en";
        public static string Text(string text) => text;
        public static void Message(string text, string title) => Modern.Ask(Form.ActiveForm, title, text, "OK");
        public static void Attach(Form form) { }
    }
}
