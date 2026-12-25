// SPDX-License-Identifier: GPL-3.0-or-later
// Adds the FRIENDS tab's calls to a COPY of the launcher's sources:  patcher <folder with OpenSmash.Launcher's .cs files>
// Places are found by the code's structure (which method, which switch), so spacing, comments, moved files and new code
// around them do not matter. A place that is missing, or there twice, stops everything: exit 1 and the reason.
// The last line printed is "has: A+B+...": optional launcher members the tab uses when they exist.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

string folder = args[0];
var files = Directory.GetFiles(folder, "*.cs").ToDictionary(f => f, f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), new CSharpParseOptions(LanguageVersion.Latest)).GetCompilationUnitRoot());
var edits = new List<(string File, int At, string Text)>();
var form = files.SelectMany(f => f.Value.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.Text == "LauncherForm" && c.Parent is not TypeDeclarationSyntax).Select(c => (File: f.Key, Class: c))).ToList();
var members = form.SelectMany(f => f.Class.Members.Select(m => (f.File, Member: m))).ToList();

T One<T>(IEnumerable<T> found, string what)
{
    var list = found.Take(2).ToList();
    return list.Count == 1 ? list[0] : throw new InvalidOperationException((list.Count == 0 ? "not found: " : "found more than once: ") + what);
}
(string File, MethodDeclarationSyntax M) Method(string name, params string[] types) => One(
    members.Where(m => m.Member is MethodDeclarationSyntax d && d.Identifier.Text == name
        && d.ParameterList.Parameters.Select(p => p.Type!.ToString().TrimEnd('?').Split('.').Last()).SequenceEqual(types)).Select(m => (m.File, (MethodDeclarationSyntax)m.Member)),
    $"the method {name}({string.Join(", ", types)})");
static string Str(SyntaxNode? n) => n is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } l ? l.Token.ValueText : "";
static bool Calls(SyntaxNode n, string name) => n.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax id && id.Identifier.Text == name);
BlockSyntax Body(MethodDeclarationSyntax m) => m.Body ?? throw new InvalidOperationException(m.Identifier.Text + " has no body");
void Before(string file, SyntaxNode n, string text) => edits.Add((file, n.SpanStart, text));
void After(string file, SyntaxNode n, string text) => edits.Add((file, n.Span.End, text));

try
{
    if (members.Any(m => m.Member is MethodDeclarationSyntax { Identifier.Text: "PaintFriends" } or PropertyDeclarationSyntax { Identifier.Text: "FriendsPage" })) throw new InvalidOperationException("this launcher has a Friends page of its own");

    // 1. the header's list of pages
    var pages = One(members.Where(m => m.Member is FieldDeclarationSyntax f && f.Declaration.Variables.Any(v => v.Identifier.Text == "HeaderPages")), "the field HeaderPages");
    var news = One(pages.Member.DescendantNodes().OfType<TupleExpressionSyntax>().Where(t => t.Arguments.Count == 2 && Str(t.Arguments[0].Expression) == "nav:news"), "NEWS in HeaderPages");
    var firstPage = pages.Member.DescendantNodes().OfType<TupleExpressionSyntax>().First();
    Before(pages.File, firstPage, "(\"nav:friends\", \"HOME\"), ");

    // 2. which header page a view belongs to
    var of = One(members.Where(m => m.Member is MethodDeclarationSyntax { Identifier.Text: "HeaderPageOf" }), "the method HeaderPageOf");
    var arms = One(of.Member.DescendantNodes().OfType<SwitchExpressionSyntax>(), "the switch in HeaderPageOf");
    Before(of.File, arms.Arms[0], "\"friends\" => \"nav:friends\", ");

    // 3. painting the page
    var paint = One(members.SelectMany(m => m.Member.DescendantNodes().OfType<SwitchSectionSyntax>().Where(s => Calls(s, "PaintNews") && s.Labels.OfType<CaseSwitchLabelSyntax>().Any(l => Str(l.Value) == "news")).Select(s => (m.File, s))), "the switch that paints NEWS");
    var painted = One(paint.s.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.Expression.ToString() == "PaintNews"), "PaintNews in the switch");
    if (painted.ArgumentList.Arguments.Count != 3) throw new InvalidOperationException("PaintNews takes other arguments now");
    Before(paint.File, paint.s, $"case \"friends\": PaintFriends{painted.ArgumentList}; break;\n                ");

    // 4. opening it
    var go = Method("GoView", "string", "bool");
    string view = go.M.ParameterList.Parameters[0].Identifier.Text;
    var set = One(Body(go.M).Statements.OfType<ExpressionStatementSyntax>().Where(s => s.Expression is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.Text: "_view" } }), "where GoView sets _view");
    var enter = Body(go.M).Statements.FirstOrDefault(s => s.SpanStart > set.SpanStart && Calls(s, "NewsEnter")) ?? throw new InvalidOperationException("not found: where GoView enters NEWS");
    Before(go.File, enter, $"if ({view} == \"friends\") FriendsEnter();\n            ");

    // 5. clicks: after the start screen's, before every page's
    var hit = Method("ActivateHit", "string");
    string id = hit.M.ParameterList.Parameters[0].Identifier.Text;
    var statements = Body(hit.M).Statements;
    var boot = statements.LastOrDefault(s => s is IfStatementSyntax && Calls(s, "ActivateBootHit"));
    Before(hit.File, boot == null ? statements[0] : statements[statements.IndexOf(boot) + 1], $"if (ActivateFriendsHit({id})) return;\n            ");

    // 6. keys: where the pages' own keys begin (every prompt above it keeps its keys)
    var key = Method("OnKeyDown", "object", "KeyEventArgs");
    string e = key.M.ParameterList.Parameters[1].Identifier.Text;
    var play = One(Body(key.M).Statements.OfType<IfStatementSyntax>().Where(s => Calls(s.Statement, "PlayKey")), "where OnKeyDown gives keys to PLAY");
    Before(key.File, play, $"if (_view == \"friends\") {{ FriendsKey({e}); return; }}\n            ");

    // 7. the wheel
    var wheel = Method("OnMouseWheel", "object", "MouseEventArgs");
    Before(wheel.File, Body(wheel.M).Statements[0], $"if (_view == \"friends\") {{ FriendsWheel({wheel.M.ParameterList.Parameters[1].Identifier.Text}.Delta); return; }}\n            ");

    // 8. PLAY while a game runs (also one that Friends started): that one comes to the front, no second one starts. Nice to have
    foreach (string start in new[] { "StartPlay", "StartPlayCore" })
        if (members.Where(m => m.Member is MethodDeclarationSyntax { Body: not null } d && d.Identifier.Text == start && d.ReturnType.ToString() is "void" or "Task" && d.Modifiers.Any(x => x.Text == "async")).ToList() is [var one])
            Before(one.File, Body((MethodDeclarationSyntax)one.Member).Statements[0], "if (FriendsGameRuns()) return;\n            ");

    // 9. the scale of everything drawn is the height's: where the window is narrower than 16:9 (snapped to a side) the width's. Nice to have
    var scale = members.Where(m => m.Member is MethodDeclarationSyntax { Identifier.Text: "OnPaint" }).SelectMany(m => m.Member.DescendantNodes().OfType<LocalDeclarationStatementSyntax>()
        .Where(s => s.Declaration.Variables is [{ Identifier.Text: "s", Initializer: { } i }] && i.Value.NormalizeWhitespace().ToString() == "H / 720f").Select(s => (m.File, s))).ToList();
    if (scale is [var drawn] && drawn.s.Parent!.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.Text == "W" && v.SpanStart < drawn.s.SpanStart))
        After(drawn.File, drawn.s, " if (W / 1280f < s * 0.99f) s = W / 1280f;");

    // (the key hints under the page: nice to have)
    var hints = members.SelectMany(m => m.Member.DescendantNodes().OfType<SwitchExpressionArmSyntax>().Where(a => a.Pattern is ConstantPatternSyntax c && Str(c.Expression) == "news" && Str(a.Expression).Contains("ESC")).Select(a => (m.File, a))).ToList();
    if (hints.Count == 1) Before(hints[0].File, hints[0].a, "\"friends\" => \"\\u2191 \\u2193  CHOOSE     ENTER  JOIN     ESC  BACK\",\n                ");

    // 10. the home draws the whole window: the header, the Discord card and the status line belong to the other pages
    var whole = One(members.Where(m => m.Member is MethodDeclarationSyntax { Identifier.Text: "OnPaint" } d && Calls(d, "PaintHeader")), "the method that paints the header");
    foreach (string part in new[] { "PaintHeader", "PaintDiscordCard", "PaintStatus" })
        foreach (var call in whole.Member.DescendantNodes().OfType<ExpressionStatementSyntax>().Where(s => s.Expression is InvocationExpressionSyntax i && i.Expression.ToString() == part && s.Parent is BlockSyntax))
            Before(whole.File, call, "if (_view != \"friends\") ");

    // 11. BACK from a page that was opened from the home, and from the first one, leads home. Nice to have
    if (members.Where(m => m.Member is MethodDeclarationSyntax { Identifier.Text: "GoBack", Body: not null }).ToList() is [var back] && members.Any(m => m.Member is FieldDeclarationSyntax f && f.Declaration.Variables.Any(v => v.Identifier.Text == "_navBack")))
        Before(back.File, Body((MethodDeclarationSyntax)back.Member).Statements[0], "if (_navBack.Count == 0 && _view != \"friends\") { GoView(\"friends\"); _navBack.Clear(); return; }\n            ");

    // 12. one launcher: a second one brings the first to the front instead of ending without a word. Nice to have
    var second = files.SelectMany(f => f.Value.DescendantNodes().OfType<IfStatementSyntax>().Where(i => i.Condition.ToString() == "!createdNew" && i.Statement is ReturnStatementSyntax).Select(i => (File: f.Key, i))).ToList();
    if (second is [var one2]) Before(one2.File, one2.i, "if (!createdNew) FriendsBoot.ShowOther();\n            ");

    // 13. OpenSmash's own update button: a version nobody tried with Friends waits (core\\Keep.cs). Nice to have
    if (members.Where(m => m.Member is MethodDeclarationSyntax { Identifier.Text: "ApplyUpdateAsync", Body: not null } u && u.ReturnType.ToString() == "Task").ToList() is [var apply])
        Before(apply.File, Body((MethodDeclarationSyntax)apply.Member).Statements[0], "if (!FriendsMayUpdate()) return;\n            ");

    // 14. under the home nothing of the other pages is drawn, and not a second clock's pictures. Nice to have
    foreach (string part in new[] { "g.DrawImageUnscaled(_bg, 0, 0);", "EnsureField(W, H);" , "DrawField(g, W, H, home ? 1f : 0.55f);" })
        if (whole.Member.DescendantNodes().OfType<ExpressionStatementSyntax>().Where(s => s.ToString() == part && s.Parent is BlockSyntax).ToList() is [var under]) Before(whole.File, under, "if (_view != \"friends\") ");
    if (whole.Member.DescendantNodes().OfType<IfStatementSyntax>().Where(i => i.Condition.ToString().StartsWith("_loadOn") && Calls(i.Statement, "PaintLoad")).ToList() is [var load]) Before(whole.File, load, "if (_view != \"friends\") ");
    if (members.Where(m => m.Member is MethodDeclarationSyntax { Identifier.Text: "OnAnimTick", Body: not null }).ToList() is [var tick] && Body((MethodDeclarationSyntax)tick.Member).Statements.Last() is IfStatementSyntax all && all.ToString().Contains("Invalidate()"))
        Before(tick.File, all, "if (_view == \"friends\" && !FriendsPaints()) return;\n            ");

    // 15. OpenSmash's start screen (its update) in the home's look: Waits says what it says
    var fields = members.Select(m => m.Member).OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables.Select(v => v.Identifier.Text)).ToHashSet();
    if (new[] { "_boot", "_bootTitle", "_bootText", "_bootNote", "_loadLabel", "_loadProgress" }.All(fields.Contains)
        && whole.Member.DescendantNodes().OfType<IfStatementSyntax>().Where(i => Calls(i.Statement, "PaintBootScreen")).ToList() is [var boots]) Before(whole.File, boots, "if (_view != \"friends\") ");

    foreach (var file in edits.GroupBy(x => x.File))
    {
        string text = files[file.Key].ToFullString();
        foreach (var x in file.OrderByDescending(x => x.At)) text = text.Insert(x.At, x.Text);
        var errors = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest)).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0) throw new InvalidOperationException("the edited " + Path.GetFileName(file.Key) + " does not parse: " + errors[0]);
        File.WriteAllText(file.Key, text);
    }
    var optional = new[] { "YuzuGameRunning", "ArenaGameRunningNow", "StartPlayCore", "_privatePlay", "_launchMode", "_startingPlay", "_gameProcess", "_padPressing", "StartPlay", "OpenPlayPage",
        "AccountMode", "AccountSignIn", "AccountSignOut", "_account", "_accountBusy", "_accountError", "_accountCancel", "_updateMessage", "_lastUpdateWhy",
        "_boot", "_bootTitle", "_bootText", "_bootNote", "_loadLabel", "_loadProgress", "_loadOn" };
    var names = members.SelectMany(m => m.Member switch
    {
        MethodDeclarationSyntax d => d.ParameterList.Parameters.All(p => p.Default != null) ? new[] { d.Identifier.Text } : Array.Empty<string>(),
        FieldDeclarationSyntax f => f.Declaration.Variables.Select(v => v.Identifier.Text), PropertyDeclarationSyntax o => new[] { o.Identifier.Text }, _ => Array.Empty<string>(),
    }).ToHashSet();
    Console.WriteLine(edits.Count + " places edited");
    Console.WriteLine("has: " + string.Join("+", optional.Where(names.Contains).Select(n => "FRIENDS_HAS_" + n).Concat(names.Contains("OnLoad") ? Array.Empty<string>() : new[] { "FRIENDS_FREE_OnLoad" })));
    return 0;
}
catch (InvalidOperationException x) { Console.WriteLine(x.Message); return 1; }
