using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Znatch.Agents;

// How ZntchAI's messages look: Markdown (paragraphs, headings, lists, tables, quotes, code), links that show their name and open a
// preview (Ctrl+click: a tab), and under a message Discord-style cards for its links.
public static class ChatRender
{
    public static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily Text = new("Segoe UI Variable Text, Segoe UI");

    // a read-only page of text without the text-box look (Windows' style draws a field around a focused box)
    static readonly ControlTemplate Plain = MakePlain();

    // a text box that is only its text (scrolls when it gets long); what's around it draws the field
    public static readonly ControlTemplate Bare = MakeBare();

    static ControlTemplate MakeBare()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, new TemplateBindingExtension(TextBox.VerticalScrollBarVisibilityProperty));
        host.SetValue(UIElement.FocusableProperty, false);
        var t = new ControlTemplate(typeof(TextBox)) { VisualTree = host };
        t.Seal();
        return t;
    }

    static ControlTemplate MakePlain()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        host.SetValue(UIElement.FocusableProperty, false);
        var t = new ControlTemplate(typeof(RichTextBox)) { VisualTree = host };
        t.Seal();
        return t;
    }

    static readonly Regex Inline = new(@"\[(?<t>[^\]\n]+)\]\((?<u>https?://(?:[^\s()]|\([^\s()]*\))+)\)|(?<b>https?://[^\s<>()\[\]""'|]+[^\s<>()\[\]""'.,;:!?|])|\*\*\*(?<bi>[^*\n]+?)\*\*\*|\*\*(?<s>.+?)\*\*|(?<![*\w])\*(?<i>[^*\s](?:[^*\n]*?[^*\s])?)\*(?![*\w])|~~(?<x>[^~\n]+)~~|```(?<c>[^`\n]+?)```|`(?<c>[^`\n]+)`",
                                       RegexOptions.Compiled);

    // one line of the conversation as it shows in a chat; display: the orb's large, light type
    public static FrameworkElement Line(ChatLine line, bool display = false)
    {
        if (line.IsStep)
        {
            var step = new TextBlock { Text = line.Text.StartsWith("zgoda (") ? line.Text : Human(line.Text), FontSize = 12, Opacity = 0.62, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 2), ToolTip = line.Text };
            step.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
            return step;
        }
        if (line.IsPage) return PageChip(line);
        var doc = Document(line.Text, display, out var urls);
        var box = new RichTextBox
        {
            Document = doc, IsReadOnly = true, IsDocumentEnabled = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(0), IsTabStop = false, Cursor = Cursors.Arrow, Template = Plain, FocusVisualStyle = null,
            MinHeight = 0, // the theme's 32 left a gap under a one-line message
            SelectionBrush = new SolidColorBrush(ZMark.Accent) { Opacity = 0.35 },
        };
        box.SetResourceReference(Control.ForegroundProperty, "ZText");
        var bubble = new Border { Padding = line.Mine ? new Thickness(13, 8, 13, 8) : new Thickness(2, 4, 2, 4), Child = box }.R(16);
        if (line.Mine)
        {
            // your message on the right, tinted
            bubble.HorizontalAlignment = HorizontalAlignment.Right;
            bubble.MaxWidth = Math.Min(300, MineWidth(line.Text, doc)); // as wide as what you wrote
            if (doc.Blocks.LastBlock is Paragraph end) end.Margin = new Thickness(end.Margin.Left, end.Margin.Top, end.Margin.Right, 0);
            Glass(bubble, edge: true);
            bubble.BorderThickness = new Thickness(1);
        }
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        if (line.Thumbs is { Count: > 0 } thumbs)
        {
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var t in thumbs)
                try
                {
                    var img = new Image { Source = Pictures.Load(Convert.FromBase64String(t), 0), MaxWidth = 140, MaxHeight = 110, Stretch = Stretch.Uniform };
                    row.Children.Add(new Border { ClipToBounds = true, Margin = new Thickness(4, 0, 0, 0), Child = img }.R(10));
                }
                catch (Exception ex) when (ex is FormatException or NotSupportedException or System.IO.IOException) { }
            stack.Children.Add(row);
        }
        stack.Children.Add(bubble);
        if (!line.Mine)
        {
            foreach (var u in urls.Distinct().Take(3)) // the first three links get a card
                stack.Children.Add(Embed(u));
            stack.Children.Add(CopyButton(line.Text));
        }
        return stack;
    }

    static double MineWidth(string text, FlowDocument doc)
    {
        if (doc.Blocks.Any(b => b is not Paragraph)) return 300; // a list, code or a table takes the room it can
        return 44 + text.Split('\n').Max(l => new FormattedText(l.TrimEnd(), System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Text, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), doc.FontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace);
    }

    // your message, the page it's about, the answer under the pointer: glass in the theme's colour in the classic look, a flat tint in the others
    public static Border Glass(Border b, bool edge = false)
    {
        b.SetResourceReference(Border.BackgroundProperty, "ZGlass");
        if (edge) b.SetResourceReference(Border.BorderBrushProperty, "ZGlassEdge");
        return b;
    }

    // one click: the whole answer on the clipboard (plain text, as written)
    static FrameworkElement CopyButton(string text)
    {
        var icon = new TextBlock { Text = "\uE8C8", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
        var label = new TextBlock { Text = "Kopiuj", FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } };
        var face = new Border { Padding = new Thickness(8, 3, 9, 3), Child = row, Background = Brushes.Transparent, Opacity = 0.6 }.R(10);
        foreach (var t in new[] { icon, label }) t.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        var b = new Button { Content = face, Cursor = Cursors.Hand, Focusable = false, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Kopiuj odpowiedź", Margin = new Thickness(-6, 0, 0, 0) };
        b.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        b.MouseEnter += (_, _) => { face.SetResourceReference(Border.BackgroundProperty, "ZHover"); face.Opacity = 1; };
        b.MouseLeave += (_, _) => { face.Background = Brushes.Transparent; face.Opacity = 0.6; };
        b.Click += async (_, _) =>
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.COMException) { return; } // the clipboard is busy: nothing changes
            icon.Text = "\uE73E";
            label.Text = "Skopiowano";
            await Task.Delay(1500);
            icon.Text = "\uE8C8";
            label.Text = "Kopiuj";
        };
        System.Windows.Automation.AutomationProperties.SetName(b, "Kopiuj odpowiedź");
        return b;
    }

    // ---------- steps in words: "badacz: open_tab {"url":"https://groq.com/pricing"}" → "badacz · Otwiera groq.com/pricing" ----------

    public static string Human(string step)
    {
        var m = Regex.Match(step, @"^(?:(?<who>[^:{}\s]+):\s)?(?<tool>[A-Za-z0-9_-]+)\s*(?<args>.*)$", RegexOptions.Singleline);
        if (!m.Success) return step;
        string args = m.Groups["args"].Value, who = m.Groups["who"].Value;
        static string U(string v) { try { return Regex.Unescape(v); } catch (ArgumentException) { return v; } } // a cut-off escape stays as it is
        string Arg(string name) => Regex.Match(args, "\"" + name + "\"\\s*:\\s*(?:\"(?<v>[^\"]*)\"?|(?<v>-?\\d+))") is { Success: true } a ? U(a.Groups["v"].Value) : "";
        string Url(string u) => u.Length > 0 ? Short(u) : "stronę";
        var text = m.Groups["tool"].Value switch
        {
            "open_tab" => $"Otwiera {Url(Arg("url"))}",
            "read_page" => "Czyta stronę",
            "screenshot" => "Robi zrzut strony",
            "click" => $"Klika element {Arg("ref")}",
            "type" => $"Wpisuje „{Trim(Arg("text"), 30)}”",
            "scroll" => "Przewija",
            "wait_for" => Arg("text") is { Length: > 0 } w ? $"Czeka na „{Trim(w, 30)}”" : "Czeka chwilę",
            "run_js" => "Uruchamia kod na stronie",
            "list_tabs" => "Patrzy na karty",
            "close_tab" => "Zamyka kartę",
            "switch_tab" => "Przełącza kartę",
            "group_tabs" => $"Grupuje karty „{Arg("name")}”",
            "split_view" => "Dzieli widok",
            "pin_tab" => "Przypina kartę",
            "search_history" => $"Szuka w historii „{Trim(Arg("query"), 30)}”",
            "list_bookmarks" => "Przegląda zakładki",
            "add_bookmark" => "Dodaje zakładkę",
            "list_spaces" => "Patrzy na przestrzenie",
            "switch_space" => "Zmienia przestrzeń",
            "list_downloads" => "Przegląda pobrane",
            "browser_command" => Commands.ById(Arg("command"))?.Label is { } label ? label : "Wykonuje polecenie przeglądarki",
            "set_theme" => $"Zmienia motyw na {Arg("theme")}",
            "read_memory" => "Czyta pamięć",
            "write_memory" => Arg("topic") is { Length: > 0 } topic ? $"Zapamiętuje ({topic})" : "Zapisuje w pamięci",
            "set_identity" => Arg("name") is { Length: > 0 } nm ? $"Przyjmuje imię {nm}" : "Zapisuje, jak ma się zachowywać",
            "set_avatar" => "Rysuje sobie zdjęcie profilowe",
            "run_skill" => $"Używa umiejętności {Arg("name")}",
            "schedule_task" => "Planuje zadanie",
            "list_tasks" => "Patrzy na zadania",
            "cancel_task" => "Usuwa zadanie",
            "delegate" => $"Zleca agentowi {Arg("agent")}: {Trim(Arg("task"), 50)}",
            "create_agent" => $"Tworzy agenta {Arg("name")}",
            "ask_user" => "Pyta Cię o decyzję",
            var t when t.StartsWith("mcp__") && t.Split("__") is [_, var srv, .. var rest] => $"MCP {srv}: {string.Join("__", rest)}",
            _ => step,
        };
        return who.Length > 0 ? $"{who} · {text}" : text;
    }

    static string Trim(string s, int n) => s.Length > n ? s[..n] + "…" : s;

    // ---------- Markdown: paragraphs, headings, lists, tables, quotes, code ----------

    static readonly Regex Bullet = new(@"^(?<ind>\s*)(?:[-*•+]|(?<n>\d+)[.)])\s+(?<t>.*)$", RegexOptions.Compiled);
    static readonly Regex Heading = new(@"^(?<h>#{1,6})\s+(?<t>.*?)(?:\s+#+)?\s*$", RegexOptions.Compiled);
    static readonly Regex TableRule = new(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$", RegexOptions.Compiled);
    static readonly Regex Rule = new(@"^\s*([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);

    public static FlowDocument Document(string text, bool display, out List<string> urls)
    {
        var found = new List<string>();
        var doc = new FlowDocument
        {
            FontFamily = Text, FontSize = display ? 14.5 : 13.5, PagePadding = new Thickness(0), // readable: the text face, normal weight
            FontWeight = FontWeights.Normal, LineHeight = display ? 22 : 20, TextAlignment = TextAlignment.Left,
        };
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var lists = new List<(int Level, List List)>(); // open lists, outermost first
        Paragraph? para = null; // lines that follow each other make one paragraph; an empty line ends it
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i].TrimEnd();
            var t = l.TrimStart();
            if (t.StartsWith("```") && t.IndexOf("```", 3, StringComparison.Ordinal) < 0) // ```x``` on one line is inline code
            {
                lists.Clear(); para = null;
                var code = new List<string>();
                while (++i < lines.Length && !lines[i].TrimStart().StartsWith("```")) code.Add(lines[i]);
                doc.Blocks.Add(CodeBlock(string.Join("\n", code)));
                continue;
            }
            // a table: a row of cells, then a |---|---| line under it
            if (t.Contains('|') && i + 1 < lines.Length && TableRule.IsMatch(lines[i + 1]) && Cells(lines[i + 1]).Length == Cells(t).Length)
            {
                lists.Clear(); para = null;
                var rows = new List<string[]> { Cells(t) };
                var align = Cells(lines[i + 1].Trim()).Select(c => c.StartsWith(':') && c.EndsWith(':') ? TextAlignment.Center : c.EndsWith(':') ? TextAlignment.Right : TextAlignment.Left).ToArray();
                i++;
                while (i + 1 < lines.Length && lines[i + 1].Trim() is { Length: > 0 } row && row.Contains('|')) { rows.Add(Cells(row)); i++; }
                doc.Blocks.Add(Table(rows, align, doc.FontSize, found));
                continue;
            }
            if (Bullet.Match(l) is { Success: true } b && !Rule.IsMatch(t))
            {
                para = null;
                var numbered = b.Groups["n"].Success;
                int level = b.Groups["ind"].Value.Replace("\t", "    ").Length / 2;
                while (lists.Count > 0 && lists[^1].Level > level) lists.RemoveAt(lists.Count - 1); // back out to the parent list
                bool nest = lists.Count > 0 && lists[^1].Level < level && lists[^1].List.ListItems.LastListItem != null;
                if (lists.Count == 0 || nest || (lists[^1].List.MarkerStyle == TextMarkerStyle.Decimal) != numbered)
                {
                    var fresh = new List { MarkerStyle = numbered ? TextMarkerStyle.Decimal : (nest ? TextMarkerStyle.Circle : TextMarkerStyle.Disc),
                                           Margin = new Thickness(0, 0, 0, nest ? 0 : 10), Padding = new Thickness(20, 0, 0, 0) };
                    if (numbered && int.TryParse(b.Groups["n"].Value, out var first) && first > 1) fresh.StartIndex = first;
                    if (nest) lists[^1].List.ListItems.LastListItem!.Blocks.Add(fresh); // a sub-list lives inside its point
                    else
                    {
                        if (lists.Count > 0) lists.RemoveAt(lists.Count - 1); // another kind of marker on the same level
                        if (lists.Count > 0 && lists[^1].List.ListItems.LastListItem is { } parent) parent.Blocks.Add(fresh);
                        else doc.Blocks.Add(fresh);
                    }
                    lists.Add((level, fresh));
                }
                var item = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
                AddInlines(item.Inlines, b.Groups["t"].Value, found);
                lists[^1].List.ListItems.Add(new ListItem(item));
                continue;
            }
            if (t.Length == 0) { para = null; lists.Clear(); continue; }
            // a list item's wrapped line (indented, right under it) stays in the item
            if (lists.Count > 0 && l.StartsWith("  ") && lists[^1].List.ListItems.LastListItem?.Blocks.FirstBlock is Paragraph last)
            {
                last.Inlines.Add(new Run(" "));
                AddInlines(last.Inlines, t, found);
                continue;
            }
            lists.Clear();
            if (Rule.IsMatch(t))
            {
                para = null;
                var line = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6), Opacity = 0.6 };
                line.SetResourceReference(Border.BackgroundProperty, "ZStroke");
                doc.Blocks.Add(new BlockUIContainer(line) { Margin = new Thickness(0, 0, 0, 8) });
                continue;
            }
            if (Heading.Match(t) is { Success: true } h)
            {
                para = null;
                int level = h.Groups["h"].Length;
                var head = new Paragraph
                {
                    FontFamily = Display, FontWeight = level <= 2 && Look.Current.Classic ? FontWeights.Bold : FontWeights.SemiBold,
                    FontSize = doc.FontSize * (level switch { 1 => 1.4, 2 => 1.25, 3 => 1.1, _ => 1.0 }),
                    Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 10, 0, 6), LineHeight = double.NaN,
                };
                AddInlines(head.Inlines, h.Groups["t"].Value, found);
                doc.Blocks.Add(head);
                continue;
            }
            if (t.StartsWith('>'))
            {
                para = null;
                var quote = new Paragraph { Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(12, 2, 0, 2), BorderThickness = new Thickness(3, 0, 0, 0), FontStyle = FontStyles.Italic };
                quote.SetResourceReference(Block.BorderBrushProperty, "ZAccent");
                AddInlines(quote.Inlines, t.TrimStart('>').Trim(), found);
                while (i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith('>'))
                {
                    quote.Inlines.Add(new LineBreak());
                    AddInlines(quote.Inlines, lines[++i].TrimStart().TrimStart('>').Trim(), found);
                }
                doc.Blocks.Add(quote);
                continue;
            }
            if (para == null)
            {
                para = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
                doc.Blocks.Add(para);
            }
            else para.Inlines.Add(new LineBreak());
            AddInlines(para.Inlines, t, found);
        }
        if (doc.Blocks.LastBlock is { } end) end.Margin = new Thickness(end.Margin.Left, end.Margin.Top, end.Margin.Right, 0); // no gap under the answer
        urls = found;
        return doc;
    }

    // "| a | b |" → ["a", "b"]; \| stays a pipe in the cell
    static string[] Cells(string row)
    {
        var r = row.Trim();
        if (r.StartsWith('|')) r = r[1..];
        if (r.EndsWith('|') && !r.EndsWith("\\|")) r = r[..^1];
        return Regex.Split(r, @"(?<!\\)\|").Select(c => c.Trim().Replace("\\|", "|")).ToArray();
    }

    // a table like Gemini's or Claude's: a rounded card, a tinted header, thin lines between rows
    static BlockUIContainer Table(List<string[]> rows, TextAlignment[] align, double size, List<string> urls)
    {
        int cols = rows.Max(r => r.Length);
        var grid = new Grid();
        for (int c = 0; c < cols; c++)
        {
            // wider columns for longer text, but every column keeps some room
            var avg = rows.Average(r => c < r.Length ? Math.Min(r[c].Length, 60) : 0);
            // never narrower than its longest word: "Łączność" doesn't break into "Łącznoś / ć"
            var word = rows.Where(r => c < r.Length).SelectMany(r => r[c].Replace("*", "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).DefaultIfEmpty("").MaxBy(w => w.Length)!;
            var wordWidth = new FormattedText(word, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                              new Typeface(Text, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size - 0.5, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(avg, 6, 40), GridUnitType.Star), MinWidth = Math.Clamp(wordWidth + 26, 48, 150) });
        }
        var mins = grid.ColumnDefinitions.Sum(d => d.MinWidth);
        var tint = ZMark.Accent;
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bool head = r == 0;
            var band = new Border { BorderThickness = new Thickness(0, r == 0 ? 0 : 1, 0, 0) };
            band.SetResourceReference(Border.BorderBrushProperty, "ZStroke");
            if (head) band.Background = new SolidColorBrush(Color.FromArgb(0x2E, tint.R, tint.G, tint.B));
            else if (r % 2 == 0) band.Background = new SolidColorBrush(Color.FromArgb(0x0C, 0x80, 0x80, 0x80)); // every other row a shade darker
            Grid.SetRow(band, r);
            Grid.SetColumnSpan(band, cols);
            grid.Children.Add(band);
            for (int c = 0; c < cols; c++)
            {
                var cell = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, FontSize = size - 0.5, Padding = new Thickness(12, head ? 8 : 7, 12, head ? 8 : 7),
                    FontWeight = head || c == 0 ? FontWeights.SemiBold : FontWeights.Normal, FontFamily = head ? Display : Text,
                    TextAlignment = c < align.Length ? align[c] : TextAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                };
                cell.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
                if (c < rows[r].Length) AddInlines(cell.Inlines, rows[r][c], urls);
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        // wider than the chat (a narrow panel): the table scrolls sideways, nothing is cut off and no word breaks in half
        var side = new SideScroll { Content = grid };
        side.SizeChanged += (_, _) => grid.Width = Math.Max(side.ActualWidth, mins);
        var card = new Border { BorderThickness = new Thickness(1), Child = side, SnapsToDevicePixels = true }.R(12);
        card.SetResourceReference(Border.BorderBrushProperty, "ZStroke");
        card.SetResourceReference(Border.BackgroundProperty, "ZCard");
        // the rounded corners cut the header's tint too
        side.SizeChanged += (_, e) => side.Clip = new RectangleGeometry(new Rect(e.NewSize), 11, 11);
        return new BlockUIContainer(card) { Margin = new Thickness(0, 2, 0, 12) };
    }

    static Block CodeBlock(string code)
    {
        var box = new TextBox
        {
            Text = code, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(12, 10, 12, 10), IsTabStop = false,
        };
        box.SetResourceReference(Control.ForegroundProperty, "ZText");
        var card = new Border { BorderThickness = new Thickness(1), Child = box }.R(10);
        card.SetResourceReference(Border.BackgroundProperty, "ZCard");
        card.SetResourceReference(Border.BorderBrushProperty, "ZStroke");
        return new BlockUIContainer(card) { Margin = new Thickness(0, 2, 0, 12) };
    }

    static void AddInlines(InlineCollection into, string text, List<string> urls)
    {
        int at = 0;
        foreach (Match m in Inline.Matches(text))
        {
            if (m.Index > at) into.Add(new Run(text[at..m.Index]));
            if (m.Groups["u"].Success) { into.Add(Link(m.Groups["t"].Value, m.Groups["u"].Value)); urls.Add(m.Groups["u"].Value); }
            else if (m.Groups["b"].Success) { into.Add(Link(Short(m.Groups["b"].Value), m.Groups["b"].Value)); urls.Add(m.Groups["b"].Value); }
            else if (m.Groups["bi"].Success)
            {
                var both = new Span { FontWeight = FontWeights.SemiBold, FontStyle = FontStyles.Italic };
                AddInlines(both.Inlines, m.Groups["bi"].Value, urls);
                into.Add(both);
            }
            else if (m.Groups["s"].Success)
            {
                var bold = new Span { FontWeight = FontWeights.SemiBold }; // links and code inside bold still work
                AddInlines(bold.Inlines, m.Groups["s"].Value, urls);
                into.Add(bold);
            }
            else if (m.Groups["i"].Success) into.Add(new Italic(new Run(m.Groups["i"].Value)));
            else if (m.Groups["x"].Success) into.Add(new Run(m.Groups["x"].Value) { TextDecorations = TextDecorations.Strikethrough });
            else
            {
                var c = new Run(m.Groups["c"].Value) { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5 };
                c.SetResourceReference(TextElement.BackgroundProperty, "ZCard");
                into.Add(c);
            }
            at = m.Index + m.Length;
        }
        if (at < text.Length) into.Add(new Run(text[at..]));
    }

    // a bare address shows as host and a short path: github.com/anthropics/claude-plu…
    public static string Short(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        var host = u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
        var path = u.AbsolutePath.TrimEnd('/');
        var s = host + path;
        return s.Length > 42 ? s[..41] + "…" : s;
    }

    // click: a preview; Ctrl+click: a new tab
    static Hyperlink Link(string text, string url)
    {
        // a black-and-white theme has no link colour: the line under it says it's a link
        var line = ZMark.Accent is var a && Math.Abs(a.R - a.G) < 12 && Math.Abs(a.G - a.B) < 12 ? TextDecorations.Underline : null;
        var h = new Hyperlink(new Run(text)) { ToolTip = url + "\nKliknij: podgląd · Ctrl+klik: nowa karta", TextDecorations = line, Cursor = Cursors.Hand };
        h.SetResourceReference(TextElement.ForegroundProperty, "ZAccent");
        h.MouseEnter += (_, _) => h.TextDecorations = TextDecorations.Underline;
        h.MouseLeave += (_, _) => h.TextDecorations = line;
        h.Click += (_, _) => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ZntchBrain.OpenLink(url); else ZntchBrain.Peek(url); };
        return h;
    }

    // ---------- Discord-style link cards ----------

    static FrameworkElement Embed(string url)
    {
        var bar = new Border { Width = 4, CornerRadius = new CornerRadius(2, 0, 0, 2) };
        bar.SetResourceReference(Border.BackgroundProperty, "ZAccent");
        var site = new TextBlock { FontSize = 11.5, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
        var title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), Cursor = Cursors.Hand };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ZAccent");
        title.MouseLeftButtonUp += (_, _) => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ZntchBrain.OpenLink(url); else ZntchBrain.Peek(url); };
        var desc = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.WordEllipsis, Opacity = 0.85 };
        var image = new Image { MaxWidth = 320, MaxHeight = 180, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        foreach (var t in new[] { site, desc }) t.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        var body = new StackPanel { Margin = new Thickness(12, 9, 12, 11) };
        body.Children.Add(site);
        body.Children.Add(title);
        body.Children.Add(desc);
        body.Children.Add(image);
        var row = new DockPanel();
        DockPanel.SetDock(bar, Dock.Left);
        row.Children.Add(bar);
        row.Children.Add(body);
        var card = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 4, 0, 4), MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left, Child = row, Visibility = Visibility.Collapsed };
        card.SetResourceReference(Border.BackgroundProperty, "ZCard");
        if (ZntchBrain.KnownSite(url)) _ = Fill();
        else
        {
            // nobody has been on this site yet: nothing is fetched until you ask (the address itself could carry data out)
            site.Text = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
            title.Text = Short(url);
            desc.Text = "Pokaż podgląd";
            desc.TextDecorations = TextDecorations.Underline;
            desc.Cursor = Cursors.Hand;
            desc.MouseLeftButtonUp += async (_, _) => { desc.TextDecorations = null; desc.Cursor = null; if (!await Fill()) desc.Visibility = Visibility.Collapsed; };
            card.Visibility = Visibility.Visible;
        }
        return card;

        async Task<bool> Fill()
        {
            if (await LinkPreview.Get(url) is not { } p) return false; // nothing to show: no card at all
            site.Text = p.Site;
            title.Text = p.Title;
            desc.Text = p.Description;
            desc.Visibility = p.Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (p.Color is { } c) bar.Background = new SolidColorBrush(c);
            if (p.Image is { } img && await LinkPreview.Image(img) is { } bytes)
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.StreamSource = new System.IO.MemoryStream(bytes);
                    bmp.DecodePixelWidth = 640;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();
                    image.Source = bmp;
                    image.Visibility = Visibility.Visible;
                }
                catch (Exception ex) when (ex is NotSupportedException or System.IO.IOException or System.Runtime.InteropServices.COMException or System.IO.FileFormatException) { }
            }
            card.Visibility = Visibility.Visible;
            Motion.Enter(card);
            return true;
        }
    }

    // the agent's own tab: title, address, and what you can do with it (a hidden page has no picture to show)
    static FrameworkElement PageChip(ChatLine line)
    {
        var panel = new StackPanel();
        var title = new TextBlock { Text = line.Text, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var url = new TextBlock { Text = Short(line.Url ?? ""), FontSize = 11.5, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis };
        foreach (var t in new[] { title, url }) t.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Pill("Podgląd", "Zobacz tę stronę w czacie (u góry)", () => ZntchBrain.Peek(line.Url ?? "")));
        buttons.Children.Add(Pill("Otwórz jako kartę", "Ta strona staje się Twoją kartą", () => ZntchBrain.OpenAsTab(line.TabId ?? "")));
        var text = new StackPanel { Margin = new Thickness(12, 9, 12, 11) };
        text.Children.Add(new TextBlock { Text = $"Karta {ZntchBrain.Name} (w tle)", FontSize = 11, Opacity = 0.55, Foreground = Brushes.Gray });
        text.Children.Add(title);
        text.Children.Add(url);
        text.Children.Add(buttons);
        panel.Children.Add(text);
        var card = new Border { Margin = new Thickness(0, 6, 0, 6), MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Left, Child = panel, BorderThickness = new Thickness(1) }.R(10);
        card.SetResourceReference(Border.BackgroundProperty, "ZCard");
        card.SetResourceReference(Border.BorderBrushProperty, "ZStroke");
        return card;
    }

    public static Button Pill(string text, string tip, Action click)
    {
        var b = new Button { Content = text, ToolTip = tip, Margin = new Thickness(0, 0, 6, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Pill");
        b.Click += (_, _) => click();
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }
}

// Scrolls sideways only: the wheel goes on scrolling the chat, Shift+wheel scrolls this.
sealed class SideScroll : ScrollViewer
{
    public SideScroll() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto; VerticalScrollBarVisibility = ScrollBarVisibility.Disabled; Focusable = false; }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || ScrollableWidth <= 0) return;
        ScrollToHorizontalOffset(HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }
}

// Premium motion, after SnatchVision: blocks rise in from a soft blur, on a long glide.
public static class Motion
{
    public static readonly IEasingFunction Glide = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 }; // ≈ cubic-bezier(.22,1,.36,1)
    public static readonly IEasingFunction Spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };

    public static void Enter(UIElement e, int delayMs = 0, double from = 8)
    {
        var t = new TranslateTransform(0, from);
        e.RenderTransform = t;
        var keep = e.Effect is BlurEffect ? null : e.Effect; // a shadow it had comes back afterwards
        var blur = new BlurEffect { Radius = 6, RenderingBias = RenderingBias.Performance };
        e.Effect = blur;
        e.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var dur = TimeSpan.FromMilliseconds(560);
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { BeginTime = begin, EasingFunction = Glide };
        var rise = new DoubleAnimation(from, 0, dur) { BeginTime = begin, EasingFunction = Glide };
        var sharpen = new DoubleAnimation(6, 0, dur) { BeginTime = begin, EasingFunction = Glide };
        sharpen.Completed += (_, _) => { if (e.Effect == blur) e.Effect = keep; }; // a blur left on costs every frame
        e.BeginAnimation(UIElement.OpacityProperty, fade);
        t.BeginAnimation(TranslateTransform.YProperty, rise);
        blur.BeginAnimation(BlurEffect.RadiusProperty, sharpen);
    }
}

// Link previews like Discord's: the page's own title, description, picture and colour (og: tags).
// Asked only for links in ZntchAI's answers; never for this computer or the local network.
public static class LinkPreview
{
    public sealed record Card(string Site, string Title, string Description, Uri? Image, Color? Color);

    static HttpClient? _http; // made on first use: none while the assistant is off
    static readonly ConcurrentDictionary<string, Task<Card?>> Cache = new();

    public static Task<Card?> Get(string url) => Cache.GetOrAdd(url, Fetch);

    static async Task<Card?> Fetch(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        try
        {
            if (!await IsPublic(u.Host)) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)); // the whole fetch, body included
            using var req = new HttpRequestMessage(HttpMethod.Get, u);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Znatch/0.9 (link preview)");
            req.Headers.Accept.ParseAdd("text/html");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml")) return null;
            if (resp.RequestMessage?.RequestUri is { } final && !await IsPublic(final.Host)) return null; // a redirect into the local network
            await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
            var buf = new byte[300_000]; // the head is enough; never more than 300 KB
            int n = 0, r;
            while (n < buf.Length && (r = await s.ReadAsync(buf.AsMemory(n), cts.Token)) > 0) n += r;
            return Parse(Encoding.UTF8.GetString(buf, 0, n), resp.RequestMessage?.RequestUri ?? u);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Net.Sockets.SocketException or System.IO.IOException or InvalidOperationException) { return null; }
    }

    // the card's picture, through the same guarded client, at most 2 MB
    public static async Task<byte[]?> Image(Uri u)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var resp = await Http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentType?.MediaType?.StartsWith("image/") != true) return null;
            await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
            var ms = new System.IO.MemoryStream();
            var buf = new byte[81920];
            int r;
            while ((r = await s.ReadAsync(buf, cts.Token)) > 0)
            {
                ms.Write(buf, 0, r);
                if (ms.Length > 2_000_000) return null;
            }
            return ms.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Net.Sockets.SocketException or System.IO.IOException or InvalidOperationException) { return null; }
    }

    // every connection, redirects included, checks the address it really connects to (no DNS tricks into the local network)
    static HttpClient Http => _http ??= new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = true, MaxAutomaticRedirections = 5,
        ConnectCallback = async (ctx, ct) =>
        {
            var ips = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
            if (ips.Length == 0 || !ips.All(Public)) throw new HttpRequestException("adres w sieci lokalnej");
            var sock = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            try { await sock.ConnectAsync(ips[0], ctx.DnsEndPoint.Port, ct); }
            catch { sock.Dispose(); throw; }
            return new System.Net.Sockets.NetworkStream(sock, ownsSocket: true);
        },
    }) { Timeout = TimeSpan.FromSeconds(6) };

    static readonly Regex MetaTag = new(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Attr = new(@"([\w:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.Compiled);

    public static Card? Parse(string html, Uri page)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in MetaTag.Matches(html))
        {
            var a = Attr.Matches(m.Value).ToDictionary(x => x.Groups[1].Value.ToLowerInvariant(), x => x.Groups[2].Success ? x.Groups[2].Value : x.Groups[3].Value);
            var key = a.GetValueOrDefault("property") ?? a.GetValueOrDefault("name");
            if (key != null && a.TryGetValue("content", out var v) && !meta.ContainsKey(key)) meta[key] = WebUtility.HtmlDecode(v).Trim();
        }
        var title = meta.GetValueOrDefault("og:title") ?? meta.GetValueOrDefault("twitter:title")
                    ?? (Regex.Match(html, @"<title[^>]*>([^<]{1,300})</title>", RegexOptions.IgnoreCase) is { Success: true } t ? WebUtility.HtmlDecode(t.Groups[1].Value).Trim() : null);
        if (string.IsNullOrWhiteSpace(title)) return null;
        var desc = meta.GetValueOrDefault("og:description") ?? meta.GetValueOrDefault("description") ?? "";
        if (desc.Length > 300) desc = desc[..300] + "…";
        var host = page.Host.StartsWith("www.") ? page.Host[4..] : page.Host;
        Uri? image = (meta.GetValueOrDefault("og:image") ?? meta.GetValueOrDefault("twitter:image")) is { Length: > 0 } im
                     && Uri.TryCreate(page, im, out var iu) && iu.Scheme is "http" or "https" ? iu : null;
        Color? color = null;
        if (meta.GetValueOrDefault("theme-color") is { Length: > 0 } tc)
            try { color = (Color)ColorConverter.ConvertFromString(tc); } catch (FormatException) { }
        return new Card(meta.GetValueOrDefault("og:site_name") ?? host, title.Length > 120 ? title[..120] + "…" : title, desc, image, color);
    }

    // only addresses on the internet: not this computer, not the home or office network
    static async Task<bool> IsPublic(string host)
    {
        if (host.Length == 0 || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local") || host.EndsWith(".lan")) return false;
        var ips = IPAddress.TryParse(host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host);
        return ips.Length > 0 && ips.All(Public);
    }

    public static bool Public(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal) return false;
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return true;
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                 || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var c = Parse("""<html><head><title>X</title><meta property="og:title" content="Discord &amp; friends"><meta content="Chat" name="description"><meta property='og:image' content='/i.png'><meta name="theme-color" content="#5865F2"></head>""", new Uri("https://discord.com/a"));
        Debug.Assert(c is { Title: "Discord & friends", Description: "Chat", Site: "discord.com" } && c.Image?.AbsoluteUri == "https://discord.com/i.png" && c.Color != null, "og tags are read");
        Debug.Assert(!Public(IPAddress.Parse("192.168.1.1")) && !Public(IPAddress.Parse("127.0.0.1")) && !Public(IPAddress.Parse("10.2.3.4")) && Public(IPAddress.Parse("140.82.112.3")), "no local network");
        var sh = ChatRender.Short("https://github.com/anthropics/claude-plugins-official");
        Debug.Assert(sh.StartsWith("github.com/anthropics/claude-") && sh.EndsWith('…') && sh.Length == 42, "a long address is shortened");
    }
}
