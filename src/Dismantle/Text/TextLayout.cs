using Dismantle.Config;
using Dismantle.Core;

namespace Dismantle.Text;

/// <summary>Jedno słowo z OCR (współrzędne ekranu).</summary>
internal sealed record OcrWordInfo(string Text, RectD Rect);

/// <summary>Jedna linia z OCR.</summary>
internal sealed class OcrLineInfo
{
    public OcrLineInfo(List<OcrWordInfo> words)
    {
        Words = words.OrderBy(w => w.Rect.Left).ToList();
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var w in Words)
        {
            l = Math.Min(l, w.Rect.Left);
            t = Math.Min(t, w.Rect.Top);
            r = Math.Max(r, w.Rect.Right);
            b = Math.Max(b, w.Rect.Bottom);
        }
        Rect = new RectD(l, t, r, b);
    }

    public List<OcrWordInfo> Words { get; }
    public RectD Rect { get; }
    public double Height => Rect.Height;
    public string Text => string.Join(' ', Words.Select(w => w.Text));
    public int Paragraph { get; set; } = -1;
}

/// <summary>Akapit: linie leżące blisko siebie, tej samej wielkości, w jednej kolumnie.</summary>
internal sealed class TextParagraph
{
    public required List<List<OcrLineInfo>> Rows { get; init; }   // wiersze od góry; w wierszu fragmenty od lewej
    public required List<OcrWordInfo> Words { get; init; }         // słowa w kolejności czytania
    public required List<int> WordRow { get; init; }               // numer wiersza dla każdego słowa
    public required RectD Rect { get; init; }
    public required double LineHeight { get; init; }

    /// <summary>Czy na danym słowie kończy się zdanie (wyliczane raz, w TextLayout.Build).</summary>
    public bool[] SentenceEnd { get; set; } = [];

    public RectD RowRect(int row) => Union(Rows[row].Select(l => l.Rect));

    public static RectD Union(IEnumerable<RectD> rects)
    {
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var x in rects)
        {
            l = Math.Min(l, x.Left);
            t = Math.Min(t, x.Top);
            r = Math.Max(r, x.Right);
            b = Math.Max(b, x.Bottom);
        }
        return l == double.MaxValue ? default : new RectD(l, t, r, b);
    }
}

/// <summary>Wynik OCR dla jednego zrzutu: linie pogrupowane w akapity.</summary>
internal sealed class TextSnapshot
{
    public required RectD Region { get; init; }
    public required List<OcrLineInfo> Lines { get; init; }
    public required List<TextParagraph> Paragraphs { get; init; }
    /// <summary>Odciski kafelków zrzutu, z którego powstał wynik (do wykrywania zmian na ekranie).</summary>
    public required ulong[] Tiles { get; init; }
}

/// <summary>Zaznaczony fragment tekstu: prostokąty do rozjaśnienia (1-3).</summary>
internal sealed class TextSelection
{
    public required TextUnit Unit { get; init; }
    public required List<RectD> Rects { get; init; }
    public required RectD Bounds { get; init; }
    public required double LineHeight { get; init; }
    /// <summary>Punkt wewnątrz fragmentu - do odnalezienia go po ponownym OCR.</summary>
    public required double AnchorX { get; init; }
    public required double AnchorY { get; init; }
    public string Text { get; init; } = string.Empty;

    public bool SameAs(TextSelection? other)
    {
        if (other is null || other.Unit != Unit || other.Rects.Count != Rects.Count) return false;
        for (int i = 0; i < Rects.Count; i++)
            if (!Rects[i].CloseTo(other.Rects[i], 1.5)) return false;
        return true;
    }
}

/// <summary>
/// Zamienia surowe linie z OCR na akapity i zdania oraz wybiera fragment pod kursorem.
/// Wszystko na heurystykach odległości - bez wiedzy o tym, jaki program wyświetla tekst.
/// </summary>
internal static class TextLayout
{
    /// <summary>
    /// Skróty, po których zdanie (prawie) nigdy się nie kończy - tytuły, "np.", "tzw.", odwołania przed numerem.
    /// Skróty typu "itd.", "itp.", "r." mogą kończyć zdanie, więc ich tu nie ma - o końcu decyduje wtedy wielka litera dalej.
    /// </summary>
    private static readonly HashSet<string> NeverEndAbbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        // polskie
        "np", "m.in", "tzw", "tzn", "tj", "wg", "zob", "por", "ok", "ul", "al", "os", "pl", "dr", "prof", "mgr", "inż",
        "hab", "doc", "lek", "św", "ks", "bp", "abp", "gen", "płk", "mjr", "kpt", "nr", "ang", "łac", "niem", "franc",
        "gr", "ryc", "rys", "tab", "rozdz", "str", "s", "poz", "pkt", "art", "ust", "par", "im", "tel", "ww", "jw",
        "zał", "wyd", "red", "oprac", "przyp", "tłum", "ds", "pt", "ul",
        // angielskie
        "e.g", "i.e", "vs", "mr", "mrs", "ms", "st", "jr", "sr", "fig", "no", "vol", "cf", "approx", "ca", "dept", "eq",
        "pp", "u.s", "u.k", "ed", "eds",
        // niemieckie
        "z.b", "bzw", "evtl", "ggf", "inkl", "vgl", "bspw", "d.h", "u.a", "o.g", "s.o", "s.u", "z.t", "abb", "hr", "sog",
        "geb", "jh", "bsp", "zzgl",
        // francuskie
        "mme", "mlle", "env", "av", "bd", "chap", "c.-à-d", "p.ex",
        // hiszpańskie
        "sra", "srta", "dra", "ud", "uds", "p.ej", "pág", "aprox", "núm",
        // włoskie
        "sig", "sig.ra", "dott", "ing", "avv", "pag", "vd",
        // rosyjskie
        "т.е", "т.к", "см", "напр", "им", "ул", "стр", "рис", "табл", "гл", "проф", "акад", "тыс", "млн", "млрд", "ср",
    };

    private static readonly char[] Closers = ['"', '\'', '”', '’', '»', ')', ']', '“', '*'];
    private static readonly char[] Openers = ['"', '„', '«', '(', '“', '\'', '[', '*'];

    // ---------------- Budowanie akapitów ----------------

    public static TextSnapshot Build(RectD region, List<OcrLineInfo> raw, ulong[] tiles, CapturedImage? image = null)
    {
        var lines = raw.Where(l => l.Height >= 5 && l.Rect.Width >= 3 && l.Words.Any(w => w.Text.Any(char.IsLetterOrDigit)))
                       .OrderBy(l => l.Rect.Top).ThenBy(l => l.Rect.Left).ToList();

        // Union-find: łączymy linie, które wyglądają na ten sam akapit.
        var parent = Enumerable.Range(0, lines.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        void Union(int a, int b) => parent[Find(a)] = Find(b);

        // Lewy brzeg całego wiersza (OCR potrafi podzielić wiersz na kawałki) - do wykrywania wcięć akapitów.
        var rowLeft = new double[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            rowLeft[i] = lines[i].Rect.Left;
            for (int j = 0; j < lines.Count; j++)
            {
                if (i == j) continue;
                var a = lines[i].Rect;
                var b = lines[j].Rect;
                double hMin = Math.Min(a.Height, b.Height);
                double vOverlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                if (vOverlap > 0.5 * hMin && b.Left < rowLeft[i]) rowLeft[i] = b.Left;
            }
        }

        for (int i = 0; i < lines.Count; i++)
        {
            for (int j = i + 1; j < lines.Count; j++)
            {
                var a = lines[i];
                var b = lines[j];
                double h = Math.Max(a.Height, b.Height);
                double hMin = Math.Min(a.Height, b.Height);
                if (b.Rect.Top - a.Rect.Bottom > 1.2 * h) break; // dalej już tylko niższe linie
                if (hMin < 0.7 * h) continue; // inna wielkość czcionki (np. nagłówek)

                double vOverlap = Math.Min(a.Rect.Bottom, b.Rect.Bottom) - Math.Max(a.Rect.Top, b.Rect.Top);
                if (vOverlap > 0.5 * hMin)
                {
                    // Ten sam wiersz, OCR rozdzielił go na kawałki - połącz, jeśli przerwa jest mała.
                    double hGap = Math.Max(a.Rect.Left, b.Rect.Left) - Math.Min(a.Rect.Right, b.Rect.Right);
                    if (hGap < 1.5 * h) Union(i, j);
                    continue;
                }

                var (upper, lower) = a.Rect.Top <= b.Rect.Top ? (a, b) : (b, a);
                double gap = lower.Rect.Top - upper.Rect.Bottom;
                // Górna linia wyraźnie wyższa od dolnej = nagłówek nad tekstem: odstęp mierz wysokością
                // dolnej linii, żeby nagłówek nie „przykleił się” do akapitu albo listy pod nim.
                // (Linia bez ogonków liter jest niższa, nie wyższa - tej reguły nie uruchamia.)
                bool headingAbove = upper.Height > 1.3 * lower.Height;
                double maxGap = headingAbove ? 0.85 * lower.Height : 0.85 * h;
                if (gap < -0.3 * hMin || gap > maxGap) continue;

                double xOverlap = Math.Min(a.Rect.Right, b.Rect.Right) - Math.Max(a.Rect.Left, b.Rect.Left);
                double narrower = Math.Min(a.Rect.Width, b.Rect.Width);
                bool overlaps = xOverlap > 0.3 * narrower || xOverlap > 3 * h;
                bool leftAligned = Math.Abs(a.Rect.Left - b.Rect.Left) < 1.5 * h && xOverlap > 0;
                if (!overlaps && !leftAligned) continue;

                // Wcięcie pierwszego wiersza (książki, prace pisemne): nowy akapit bez pustej linii przed nim.
                int ui = ReferenceEquals(upper, a) ? i : j, li = ReferenceEquals(lower, a) ? i : j;
                if (StartsIndentedParagraph(lines, rowLeft, ui, li, h)) continue;
                Union(i, j);
            }
        }

        var groups = lines.Select((l, i) => (l, root: Find(i))).GroupBy(x => x.root).Select(g => g.Select(x => x.l).ToList()).ToList();
        var paragraphs = new List<TextParagraph>();
        foreach (var group in groups)
        {
            var p = MakeParagraph(group);
            paragraphs.Add(p);
        }
        paragraphs = paragraphs.OrderBy(p => p.Rect.Top).ThenBy(p => p.Rect.Left).ToList();
        for (int i = 0; i < paragraphs.Count; i++)
            foreach (var row in paragraphs[i].Rows)
                foreach (var line in row)
                    line.Paragraph = i;

        foreach (var p in paragraphs)
        {
            // Punkty listy z kropką "•" - OCR zwykle nie rozpoznaje samej kropki, więc szukamy jej w pikselach.
            var bullet = new bool[p.Rows.Count];
            if (image is not null)
                for (int r = 1; r < p.Rows.Count; r++)
                    bullet[r] = HasBulletLeftOf(image, p.RowRect(r), p.LineHeight);
            p.SentenceEnd = ComputeSentenceEnds(p, ColumnRight(lines, p), bullet);
        }

        return new TextSnapshot { Region = region, Lines = lines, Paragraphs = paragraphs, Tiles = tiles };
    }

    /// <summary>
    /// Czy dolny wiersz zaczyna nowy akapit wcięciem: jest przesunięty w prawo o 1-5 wysokości linii
    /// względem górnego, a następny wiersz wraca do lewego brzegu (wcięty jest tylko pierwszy wiersz).
    /// Punkty listy z wiszącym wcięciem (wszystkie wiersze wcięte) nie spełniają tego warunku.
    /// </summary>
    private static bool StartsIndentedParagraph(List<OcrLineInfo> lines, double[] rowLeft, int upper, int lower, double h)
    {
        double indent = rowLeft[lower] - rowLeft[upper];
        if (indent < 0.9 * h || indent > 5 * h) return false;
        var up = lines[upper];
        if (up.Words.Count > 0 && rowLeft[upper] >= up.Rect.Left - 0.5 && IsListMarker(up.Words[0].Text)) return false;

        var low = lines[lower];
        for (int k = 0; k < lines.Count; k++)
        {
            if (k == upper || k == lower) continue;
            var next = lines[k];
            double gap = next.Rect.Top - low.Rect.Bottom;
            if (gap < -0.3 * h || gap > 0.85 * h) continue;
            if (Math.Abs(next.Height - low.Height) > 0.35 * h) continue;
            double xo = Math.Min(next.Rect.Right, low.Rect.Right) - Math.Max(next.Rect.Left, low.Rect.Left);
            if (xo <= 0) continue;
            return Math.Abs(rowLeft[k] - rowLeft[upper]) < 0.5 * h;
        }
        // Brak kolejnego wiersza (akapit jednowierszowy albo koniec zrzutu): górny wiersz musi kończyć się wcześniej.
        return up.Rect.Right < low.Rect.Right - 2 * h;
    }

    private static TextParagraph MakeParagraph(List<OcrLineInfo> lines)
    {
        // Wiersze: linie o podobnym środku w pionie.
        var sorted = lines.OrderBy(l => l.Rect.CenterY).ToList();
        var rows = new List<List<OcrLineInfo>>();
        foreach (var line in sorted)
        {
            var last = rows.LastOrDefault();
            if (last is not null && Math.Abs(last[0].Rect.CenterY - line.Rect.CenterY) < 0.5 * Math.Max(last[0].Height, line.Height))
                last.Add(line);
            else
                rows.Add([line]);
        }
        foreach (var row in rows) row.Sort((x, y) => x.Rect.Left.CompareTo(y.Rect.Left));

        var words = new List<OcrWordInfo>();
        var wordRow = new List<int>();
        for (int r = 0; r < rows.Count; r++)
        {
            foreach (var w in rows[r].SelectMany(l => l.Words).OrderBy(w => w.Rect.Left))
            {
                words.Add(w);
                wordRow.Add(r);
            }
        }

        var heights = lines.Select(l => l.Height).OrderBy(h => h).ToList();
        return new TextParagraph
        {
            Rows = rows,
            Words = words,
            WordRow = wordRow,
            Rect = TextParagraph.Union(lines.Select(l => l.Rect)),
            LineHeight = heights[heights.Count / 2],
        };
    }

    // ---------------- Wybór fragmentu pod kursorem ----------------

    public static TextSelection? SelectAt(TextSnapshot s, double x, double y, TextUnit unit, double pad)
    {
        var line = FindLine(s, x, y);
        if (line is null || line.Paragraph < 0) return null;
        var para = s.Paragraphs[line.Paragraph];
        int row = para.Rows.FindIndex(r => r.Contains(line));
        if (row < 0) return null;

        return unit switch
        {
            TextUnit.Line => MakeLine(para, row, pad),
            TextUnit.Paragraph => MakeParagraphSelection(para, pad),
            _ => MakeSentence(para, NearestWordInRow(para, row, x), pad),
        };
    }

    private static OcrLineInfo? FindLine(TextSnapshot s, double x, double y)
    {
        OcrLineInfo? best = null;
        double bestD = double.MaxValue;
        foreach (var l in s.Lines)
        {
            double h = l.Height;
            var r = l.Rect;
            bool near = x >= r.Left - 0.8 * h && x <= r.Right + 0.8 * h && y >= r.Top - 0.45 * h && y <= r.Bottom + 0.45 * h;
            if (!near) continue;
            double d = Distance(r, x, y);
            if (d < bestD)
            {
                bestD = d;
                best = l;
            }
        }
        return best;
    }

    private static int NearestWordInRow(TextParagraph p, int row, double x)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < p.Words.Count; i++)
        {
            if (p.WordRow[i] != row) continue;
            var r = p.Words[i].Rect;
            double d = x < r.Left ? r.Left - x : x > r.Right ? x - r.Right : 0;
            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }
        return Math.Max(best, 0);
    }

    private static TextSelection MakeLine(TextParagraph p, int row, double pad)
    {
        var rect = p.RowRect(row);
        return new TextSelection
        {
            Unit = TextUnit.Line,
            Rects = [Inflate(rect, pad)],
            Bounds = rect,
            LineHeight = p.LineHeight,
            AnchorX = rect.CenterX,
            AnchorY = rect.CenterY,
            Text = string.Join(' ', p.Rows[row].Select(l => l.Text)),
        };
    }

    private static TextSelection MakeParagraphSelection(TextParagraph p, double pad)
    {
        var first = p.RowRect(0);
        return new TextSelection
        {
            Unit = TextUnit.Paragraph,
            Rects = [Inflate(p.Rect, pad)],
            Bounds = p.Rect,
            LineHeight = p.LineHeight,
            AnchorX = first.CenterX,
            AnchorY = first.CenterY,
            Text = string.Join(' ', p.Words.Select(w => w.Text)),
        };
    }

    /// <summary>Zaznaczenie zdania zawierającego słowo nr <paramref name="word"/> - te same prostokąty, które rozjaśnia program.</summary>
    public static TextSelection SentenceAt(TextParagraph p, int word, double pad) => MakeSentence(p, word, pad);

    private static TextSelection MakeSentence(TextParagraph p, int word, double pad)
    {
        var (start, end) = SentenceAround(p, word);

        // Prostokąt dla każdego wiersza zdania.
        var rows = new List<RectD>();
        int currentRow = -1;
        var current = new List<RectD>();
        for (int i = start; i <= end; i++)
        {
            if (p.WordRow[i] != currentRow)
            {
                if (current.Count > 0) rows.Add(TextParagraph.Union(current));
                current.Clear();
                currentRow = p.WordRow[i];
            }
            current.Add(p.Words[i].Rect);
        }
        if (current.Count > 0) rows.Add(TextParagraph.Union(current));

        // Najwyżej 3 prostokąty: pierwszy wiersz, środek, ostatni wiersz.
        if (rows.Count > 3)
            rows = [rows[0], TextParagraph.Union(rows.Skip(1).Take(rows.Count - 2)), rows[^1]];

        // Wypełnij przerwy między wierszami, żeby nie było ciemnych pasków.
        for (int i = 0; i + 1 < rows.Count; i++)
        {
            double gap = rows[i + 1].Top - rows[i].Bottom;
            if (gap > 0 && gap < 1.5 * p.LineHeight)
            {
                double mid = (rows[i].Bottom + rows[i + 1].Top) / 2;
                rows[i] = rows[i] with { Bottom = mid };
                rows[i + 1] = rows[i + 1] with { Top = mid };
            }
        }

        var bounds = TextParagraph.Union(rows);
        var first = p.Words[start].Rect;

        // Margines boczny na granicy z sąsiednim zdaniem w tym samym wierszu - najwyżej pół odstępu
        // między słowami, żeby jasne pole nie wchodziło na słowa poprzedniego / następnego zdania.
        double leftPad = pad, rightPad = pad;
        if (start > 0 && p.WordRow[start - 1] == p.WordRow[start])
            leftPad = Math.Clamp((p.Words[start].Rect.Left - p.Words[start - 1].Rect.Right) / 2, 0, pad);
        if (end + 1 < p.Words.Count && p.WordRow[end + 1] == p.WordRow[end])
            rightPad = Math.Clamp((p.Words[end + 1].Rect.Left - p.Words[end].Rect.Right) / 2, 0, pad);

        var rects = new List<RectD>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            double l = i == 0 ? leftPad : pad;
            double rr = i == rows.Count - 1 ? rightPad : pad;
            rects.Add(new RectD(r.Left - l, r.Top - pad, r.Right + rr, r.Bottom + pad));
        }

        return new TextSelection
        {
            Unit = TextUnit.Sentence,
            Rects = rects,
            Bounds = bounds,
            LineHeight = p.LineHeight,
            AnchorX = first.CenterX,
            AnchorY = first.CenterY,
            Text = string.Join(' ', p.Words.Skip(start).Take(end - start + 1).Select(w => w.Text)),
        };
    }

    public static (int Start, int End) SentenceAround(TextParagraph p, int index)
    {
        int s = index;
        while (s > 0 && !p.SentenceEnd[s - 1]) s--;
        int e = index;
        while (e < p.Words.Count - 1 && !p.SentenceEnd[e]) e++;
        return (s, e);
    }

    /// <summary>
    /// Na których słowach akapitu kończą się zdania. Trzy sygnały:
    /// <list type="number">
    /// <item>interpunkcja (. ! ? …) - z wyjątkami: skróty, inicjały, numery, mała litera albo cyfra dalej;</item>
    /// <item>następny wiersz to punkt listy ("•", "1.", "a)");</item>
    /// <item>twarde złamanie wiersza: pierwsze słowo następnego wiersza zmieściłoby się jeszcze w tym wierszu,
    ///       więc tekst nie został zawinięty, tylko tu się skończył (nagłówek, punkt listy bez kropki).</item>
    /// </list>
    /// </summary>
    private static bool[] ComputeSentenceEnds(TextParagraph p, double columnRight, bool[] rowStartsWithBullet)
    {
        var words = p.Words;
        int n = words.Count;
        var ends = new bool[n];
        double h = p.LineHeight;
        for (int i = 0; i < n; i++)
        {
            bool firstInRow = i == 0 || p.WordRow[i - 1] != p.WordRow[i];
            bool lastInRow = i == n - 1 || p.WordRow[i + 1] != p.WordRow[i];
            string? next = i + 1 < n ? words[i + 1].Text : null;

            if (EndsByPunctuation(words[i].Text, firstInRow, next))
            {
                ends[i] = true;
                continue;
            }
            if (!lastInRow || next is null) continue;

            if (IsListMarker(next) || rowStartsWithBullet[p.WordRow[i + 1]])
            {
                ends[i] = true;
                continue;
            }

            double space = 0.3 * h;
            if (words[i].Rect.Right + space + words[i + 1].Rect.Width < columnRight - 0.5 * h)
                ends[i] = true;
        }
        if (n > 0) ends[n - 1] = true;
        return ends;
    }

    private static bool EndsByPunctuation(string text, bool firstInRow, string? next)
    {
        var t = text.TrimEnd(Closers);
        if (t.Length == 0) return false;
        char c = t[^1];
        if (c is not ('.' or '!' or '?' or '…')) return false;

        var nextCore = next?.TrimStart(Openers) ?? string.Empty;
        if (nextCore.Length > 0 && char.IsLower(nextCore[0])) return false; // dalej mała litera - to nie koniec zdania

        if (c == '.')
        {
            var raw = t.TrimEnd('.').TrimStart(Openers);
            var core = raw.ToLowerInvariant();
            if (core.Length > 0)
            {
                if (NeverEndAbbreviations.Contains(core)) return false;
                // Pojedyncza litera z kropką to inicjał ("J. Kowalski") albo kawałek skrótu
                // pisanego ze spacjami ("z. B.", "d. h.", "т. е.") - nie koniec zdania.
                if (core.Length == 1 && char.IsLetter(raw[0])) return false;
                if (firstInRow && IsEnumerator(core)) return false;           // "1." na początku wiersza - numer punktu
            }
            if (nextCore.Length > 0 && char.IsDigit(nextCore[0])) return false; // "s. 15", "rozdz. 4" - dalej liczba
        }
        return true;
    }

    private static bool IsEnumerator(string core) =>
        (core.Length is > 0 and <= 3 && core.All(char.IsDigit)) || (core.Length == 1 && char.IsLetter(core[0]));

    private static bool IsListMarker(string word)
    {
        var w = word.Trim();
        if (w is "•" or "·" or "◦" or "▪" or "▫" or "●" or "○" or "‣" or "■" or "□" or "-" or "-" or "*" or "✓" or "✔" or "→" or "»")
            return true;
        if (w.Length is >= 2 and <= 4 && (w[^1] == '.' || w[^1] == ')'))
        {
            var core = w[..^1];
            return core.All(char.IsDigit) || (core.Length == 1 && char.IsLetter(core[0]));
        }
        return false;
    }

    /// <summary>
    /// Czy tuż na lewo od wiersza jest mała, zwarta plamka (kropka "•", kwadracik, kreska) - znak punktu listy.
    /// Tło to najczęstsza jasność w badanym obszarze; "tusz" to piksele wyraźnie od niego różne.
    /// </summary>
    private static bool HasBulletLeftOf(CapturedImage img, RectD row, double h)
    {
        int x0 = (int)(row.Left - 1.9 * h) - img.Left, x1 = (int)(row.Left - 0.15 * h) - img.Left;
        int yc = (int)row.CenterY - img.Top;
        int y0 = yc - (int)(0.45 * h), y1 = yc + (int)(0.45 * h);
        x0 = Math.Max(x0, 0);
        y0 = Math.Max(y0, 0);
        x1 = Math.Min(x1, img.Width - 1);
        y1 = Math.Min(y1, img.Height - 1);
        if (x1 - x0 < 3 || y1 - y0 < 3) return false;

        var px = img.Pixels;
        int Lum(int x, int y)
        {
            int i = (y * img.Width + x) * 4;
            return (px[i] * 29 + px[i + 1] * 150 + px[i + 2] * 77) >> 8;
        }

        var hist = new int[32];
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                hist[Lum(x, y) >> 3]++;
        int bg = (Array.IndexOf(hist, hist.Max()) << 3) + 4;

        int count = 0, minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                if (Math.Abs(Lum(x, y) - bg) <= 70) continue;
                count++;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }
        if (count < 3) return false;
        double bw = maxX - minX + 1, bh = maxY - minY + 1;
        double fill = count / (bw * bh);
        bool dot = bw >= 0.1 * h && bw <= 0.7 * h && bh >= 0.1 * h && bh <= 0.7 * h && fill >= 0.35;
        bool dash = bw >= 0.25 * h && bw <= 0.9 * h && bh <= 0.2 * h && fill >= 0.5;
        return dot || dash;
    }

    /// <summary>Prawa krawędź kolumny tekstu: najdalej sięgająca linia o podobnym lewym brzegu i tej samej wielkości.</summary>
    private static double ColumnRight(List<OcrLineInfo> lines, TextParagraph p)
    {
        double right = p.Rect.Right;
        double h = p.LineHeight;
        foreach (var l in lines)
        {
            if (Math.Abs(l.Rect.Left - p.Rect.Left) < 2.5 * h && Math.Abs(l.Height - h) < 0.35 * h)
                right = Math.Max(right, l.Rect.Right);
        }
        return right;
    }

    // ---------------- Przechodzenie klawiszami ----------------

    /// <summary>Następny (dir = +1) albo poprzedni (dir = -1) fragment tej samej jednostki. Null, gdy nie ma go na zrzucie.</summary>
    public static TextSelection? Step(TextSnapshot s, TextSelection current, int dir, double pad)
    {
        switch (current.Unit)
        {
            case TextUnit.Line:
            {
                (TextParagraph P, int Row)? best = null;
                double bestD = double.MaxValue;
                foreach (var p in s.Paragraphs)
                {
                    for (int r = 0; r < p.Rows.Count; r++)
                    {
                        var rr = p.RowRect(r);
                        double dy = (rr.CenterY - current.Bounds.CenterY) * dir;
                        if (dy < 0.5 * current.LineHeight || !OverlapsX(rr, current.Bounds)) continue;
                        if (dy < bestD)
                        {
                            bestD = dy;
                            best = (p, r);
                        }
                    }
                }
                return best is { } b ? MakeLine(b.P, b.Row, pad) : null;
            }
            case TextUnit.Paragraph:
            {
                var next = AdjacentParagraph(s, current.Bounds, current.LineHeight, dir);
                return next is null ? null : MakeParagraphSelection(next, pad);
            }
            default:
            {
                // Odnajdź bieżące zdanie na tym zrzucie i przejdź do sąsiedniego.
                var line = FindLine(s, current.AnchorX, current.AnchorY);
                if (line is not null && line.Paragraph >= 0)
                {
                    var p = s.Paragraphs[line.Paragraph];
                    int row = p.Rows.FindIndex(r => r.Contains(line));
                    int word = NearestWordInRow(p, row, current.AnchorX);
                    var (start, end) = SentenceAround(p, word);
                    if (dir > 0 && end + 1 < p.Words.Count) return MakeSentence(p, end + 1, pad);
                    if (dir < 0 && start > 0) return MakeSentence(p, start - 1, pad);
                }

                var next = AdjacentParagraph(s, current.Bounds, current.LineHeight, dir);
                if (next is null) return null;
                return MakeSentence(next, dir > 0 ? 0 : next.Words.Count - 1, pad);
            }
        }
    }

    private static TextParagraph? AdjacentParagraph(TextSnapshot s, RectD bounds, double lineHeight, int dir)
    {
        TextParagraph? best = null;
        double bestD = double.MaxValue;
        foreach (var p in s.Paragraphs)
        {
            if (!OverlapsX(p.Rect, bounds)) continue;
            double d = dir > 0 ? p.Rect.Top - bounds.Bottom : bounds.Top - p.Rect.Bottom;
            if (d < -0.3 * lineHeight) continue; // nie w tym kierunku (albo to ten sam akapit)
            if (d < bestD)
            {
                bestD = d;
                best = p;
            }
        }
        return best;
    }

    // ---------------- Pomocnicze ----------------

    private static bool OverlapsX(RectD a, RectD b) => Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left);

    private static RectD Inflate(RectD r, double pad) => new(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);

    public static double Distance(RectD r, double x, double y)
    {
        double dx = Math.Max(Math.Max(r.Left - x, 0), x - r.Right);
        double dy = Math.Max(Math.Max(r.Top - y, 0), y - r.Bottom);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
